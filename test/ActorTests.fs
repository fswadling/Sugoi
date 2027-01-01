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

// ── Sparse morph geometry decoder (spec 107) ──

let private sparseEntries (bytes: byte array) (entryBase: uint32) (vertexCount: int) =
    let words = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint32>(bytes.AsSpan()).ToArray()
    let b = int entryBase
    let offsets = Array.init (vertexCount + 1) (fun i -> int words.[i])
    Array.init vertexCount (fun v ->
        Array.init (offsets.[v + 1] - offsets.[v]) (fun k ->
            let entry = offsets.[v] + k
            let w = b + 8 * entry
            let control = int words.[w]
            let pos = Vector3(BitConverter.UInt32BitsToSingle words.[w + 1], BitConverter.UInt32BitsToSingle words.[w + 2], BitConverter.UInt32BitsToSingle words.[w + 3])
            let normal = Vector3(BitConverter.UInt32BitsToSingle words.[w + 4], BitConverter.UInt32BitsToSingle words.[w + 5], BitConverter.UInt32BitsToSingle words.[w + 6])
            Assert.Equal(0u, words.[w + 7])
            control, pos, normal))

// ── 128-control overlap fixture (spec 107 SC-003/T023) ──

[<Fact>]
let ``128 overlap controls agree with independent source sums and reset to zero`` () =
    let vertexCount = 2
    let controls = 128
    let data =
        Array.init (controls * 12) (fun index ->
            let control = index / 12
            let slot = index % 12
            if slot < 6 then float32 (control + 1) + float32 (slot / 3)
            else float32 (control + 1) * 0.25f + float32 ((slot - 6) / 3 + 1))
    let entries =
        [ for control in 0 .. controls - 1 do
            for vertex in 0 .. vertexCount - 1 do
                let baseOffset = control * 12 + vertex * 3
                let normalOffset = control * 12 + 6 + vertex * 3
                let pos = Vector3(data.[baseOffset], data.[baseOffset + 1], data.[baseOffset + 2])
                let normal = Vector3(data.[normalOffset], data.[normalOffset + 1], data.[normalOffset + 2])
                if pos <> Vector3.Zero || normal <> Vector3.Zero then
                    yield (vertex, control, pos, normal) ]
    let bytes, baseWord = sugmGeometry vertexCount entries
    let slots = SlotMap<MorphSlot>(127u)
    for i in 1 .. 127 do do Actor.setMorphWeight slots controls i 0.5f
    let automatic = [| 1.0f |]
    let payload = Array.zeroCreate<byte> Gpu.MorphPayloadBytes
    do Actor.packCombinedWeights slots.Slots controls Gpu.MorphsMax (uint32 baseWord) payload automatic
    let entries = sparseEntries bytes (uint32 baseWord) vertexCount
    let weightOf c = if c = 0 then 1.0f else 0.5f
    for v in 0 .. vertexCount - 1 do
        let mutable pos = Vector3.Zero
        let mutable normal = Vector3.Zero
        for (control, dp, dn) in entries.[v] do
            let w = weightOf control
            pos <- pos + dp * w
            normal <- normal + dn * w
        let mutable expectedPos = Vector3.Zero
        let mutable expectedNormal = Vector3.Zero
        for c in 0 .. controls - 1 do
            let w = weightOf c
            let p = data.[c * 12 + v * 3 .. c * 12 + v * 3 + 2]
            let n = data.[c * 12 + 6 + v * 3 .. c * 12 + 6 + v * 3 + 2]
            expectedPos <- expectedPos + Vector3(p.[0], p.[1], p.[2]) * w
            expectedNormal <- expectedNormal + Vector3(n.[0], n.[1], n.[2]) * w
        Assert.InRange((pos - expectedPos).Length(), 0f, 0.0001f)
        Assert.InRange((normal - expectedNormal).Length(), 0f, 0.0001f)
        let outlineDir = if normal.LengthSquared() > 0f then Vector3.Normalize normal else Vector3.Zero
        Assert.InRange((outlineDir * 0.001f - Vector3.Normalize expectedNormal * 0.001f).Length(), 0f, 0.0001f)
    // Reset: zeroing all weights makes the payload inactive; the packed records remain readable.
    for i in 1 .. 127 do do Actor.setMorphWeight slots controls i 0f
    do Actor.packCombinedWeights slots.Slots controls Gpu.MorphsMax (uint32 baseWord) payload [| 0f |]
    Assert.Equal(0u, BitConverter.ToUInt32(payload, 516))
    let resetEntries = sparseEntries bytes (uint32 baseWord) vertexCount
    Assert.Equal(controls, resetEntries.[1].Length)

[<Fact>]
let ``ActivePose and NeutralPose switch with identical bones and clearing manual weights deactivates`` () =
    let clip name first = { Name = name; FirstFrame = first; NumFrames = 1; FrameRate = 24f; Loop = false }
    let m = createModel (model [| 0f; 0f; 0f |] None [||] [||] [| clip "ActivePose" 0; clip "NeutralPose" 1 |])
    let track = Some { AutomaticCount = 1; Samples = [| 1f; 0f |]; ClipOffsets = [| 0; 1 |] }
    let out = [| 0f |]
    let slots = SlotMap<AnimationSlot>(1u)
    slots.Add({ createSlot m.Model 0 false with Weight = 1f }) |> ignore
    let pose = createPoseFrame m.Model
    blendWithMorphs m slots.Slots pose track out
    Assert.Equal(1f, out.[0])
    slots.Slots.[0].Value <- { slots.Slots.[0].Value with AnimIndex = 1 }
    blendWithMorphs m slots.Slots pose track out
    Assert.Equal(0f, out.[0])
    let manual = SlotMap<MorphSlot>(127u)
    for i in 1 .. 127 do do Actor.setMorphWeight manual 128 i 0.5f
    let payload = Array.zeroCreate<byte> Gpu.MorphPayloadBytes
    do Actor.packCombinedWeights manual.Slots 128 Gpu.MorphsMax 8u payload [| 0f |]
    Assert.Equal(1u, BitConverter.ToUInt32(payload, 516))
    for i in 1 .. 127 do do Actor.setMorphWeight manual 128 i 0f
    do Actor.packCombinedWeights manual.Slots 128 Gpu.MorphsMax 8u payload [| 0f |]
    Assert.Equal(0u, BitConverter.ToUInt32(payload, 516))

// ── Embedded morph parser (spec 109) ──

let private embeddedPayloadOffset (bytes: byte array) : int =
    let extension = Iqm.extensions bytes |> Array.find (fun e -> e.Name = sugmFourCC)
    extension.Offset

let private rejectEmbedded (label: string) (bytes: byte array) : unit =
    let error = Assert.ThrowsAny<Exception>(fun () ->
        let model = Iqm.decode bytes
        ActorAsset.parseEmbeddedMorphs bytes model |> ignore)
    Assert.Contains(label, error.Message)

[<Fact>]
let ``parseEmbeddedMorphs reads names automatic split flat samples and geometry slice`` () =
    let positions = [| 0f; 0f; 0f;  1f; 0f; 0f |]
    let anims = [| "Idle", 2; "Sit", 1 |]
    let geometry, entryBase = sugmGeometry 2 [ (1, 1, Vector3(0f, 1f, 0f), Vector3.Zero) ]
    let bytes = embeddedIqm positions anims [| "Auto"; "Manual" |] 1 [| [| 0.25f; 0.5f |]; [| 0.75f |] |] geometry entryBase
    let model = Iqm.decode bytes
    let embedded = Option.get (ActorAsset.parseEmbeddedMorphs bytes model)
    Assert.Equal<string array>([| "Auto"; "Manual" |], embedded.Names)
    Assert.Equal(2, embedded.Count)
    Assert.Equal(1, embedded.AutomaticCount)
    let playback = Option.get embedded.Playback
    Assert.Equal(1, playback.AutomaticCount)
    Assert.Equal<float32 array>([| 0.25f; 0.5f; 0.75f |], playback.Samples)
    Assert.Equal<int array>([| 0; 2 |], playback.ClipOffsets)
    Assert.Equal(uint32 entryBase, embedded.EntryBase)
    Assert.Equal<byte array>(geometry, bytes.[embedded.GeometryOffset .. embedded.GeometryOffset + embedded.GeometryLength - 1])

[<Fact>]
let ``parseEmbeddedMorphs treats missing foreign and zero-control extensions as morphless`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 1 |]
    let baseBytes = iqmBytes positions anims
    Assert.True((ActorAsset.parseEmbeddedMorphs baseBytes (Iqm.decode baseBytes)).IsNone)
    let foreign = appendExtension (fourCC "OTHR") [| 1uy; 2uy; 3uy; 4uy |] baseBytes
    Assert.True((ActorAsset.parseEmbeddedMorphs foreign (Iqm.decode foreign)).IsNone)
    let geometry, entryBase = sugmGeometry 1 []
    let zero = embeddedIqm positions anims [||] 0 [| [||] |] geometry entryBase
    Assert.True((ActorAsset.parseEmbeddedMorphs zero (Iqm.decode zero)).IsNone)

[<Fact>]
let ``parseEmbeddedMorphs rejects more than one SUGM block`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 1 |]
    let geometry, entryBase = sugmGeometry 1 []
    let payload = buildSugmPayload 1 [| "M" |] 0 [| 1 |] [| [||] |] geometry entryBase
    let once = embeddedIqmWithPayload positions anims payload
    let twice = appendExtension sugmFourCC payload once
    let error = Assert.ThrowsAny<Exception>(fun () ->
        let model = Iqm.decode twice
        ActorAsset.parseEmbeddedMorphs twice model |> ignore)
    Assert.Contains("more than one SUGM", error.Message)

[<Fact>]
let ``parseEmbeddedMorphs rejects malformed header length and alignment`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 1 |]
    let geometry, entryBase = sugmGeometry 1 []
    let payload = buildSugmPayload 1 [| "M" |] 0 [| 1 |] [| [||] |] geometry entryBase
    let bytes = embeddedIqmWithPayload positions anims payload
    let payloadOffset = embeddedPayloadOffset bytes
    let nodeOffset = int (BitConverter.ToUInt32(bytes, 120))
    let mutate (offset: int) (value: uint32) =
        let copy = Array.copy bytes
        writeUInt32 copy (payloadOffset + offset) value
        copy
    rejectEmbedded "bad magic" (mutate 0 0u)
    rejectEmbedded "unsupported version" (mutate 4 2u)
    rejectEmbedded "payload length mismatch" (mutate 8 (uint32 (payload.Length - 4)))
    rejectEmbedded "vertex count mismatch" (mutate 12 2u)
    rejectEmbedded "morph count out of range" (mutate 16 129u)
    rejectEmbedded "automatic count out of range" (mutate 20 2u)
    rejectEmbedded "clip count mismatch" (mutate 36 2u)
    rejectEmbedded "entry base mismatch" (mutate 52 8u)
    let misaligned = Array.copy bytes
    writeUInt32 misaligned (nodeOffset + 8) (uint32 (payloadOffset - 4))
    rejectEmbedded "invalid extension data" misaligned
    let short = Array.copy bytes
    writeUInt32 short (nodeOffset + 4) 32u
    let trimmed = short.[0 .. payloadOffset + 31]
    writeUInt32 trimmed 20 (uint32 trimmed.Length)
    rejectEmbedded "truncated payload" trimmed

[<Fact>]
let ``parseEmbeddedMorphs rejects duplicate blank invalid and unterminated names`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 1 |]
    let geometry, entryBase = sugmGeometry 1 []
    let build (names: string array) =
        embeddedIqm positions anims names 0 [| [||] |] geometry entryBase
    rejectEmbedded "duplicate control name" (build [| "M"; "M" |])
    rejectEmbedded "name 1 is blank" (build [| "M"; "   " |])
    let invalidUtf8 = build [| "M" |]
    let payloadOffset = embeddedPayloadOffset invalidUtf8
    let namesOffset = int (BitConverter.ToUInt32(invalidUtf8, payloadOffset + 28))
    invalidUtf8.[payloadOffset + namesOffset] <- 0xFFuy
    rejectEmbedded "not valid UTF-8" invalidUtf8
    let unterminated = build [| "M" |]
    let namesLength = int (BitConverter.ToUInt32(unterminated, payloadOffset + 32))
    unterminated.[payloadOffset + namesOffset + namesLength - 1] <- byte 'X'
    rejectEmbedded "not terminated" unterminated

[<Fact>]
let ``parseEmbeddedMorphs validates automatic clip coverage and sample ranges`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 2; "Sit", 1 |]
    let geometry, entryBase = sugmGeometry 1 []
    let bytes = embeddedIqm positions anims [| "Auto"; "Manual" |] 1 [| [| 0.25f; 0.5f |]; [| 0.75f |] |] geometry entryBase
    let payloadOffset = embeddedPayloadOffset bytes
    let clipsOffset = int (BitConverter.ToUInt32(bytes, payloadOffset + 40))
    let samplesOffset = int (BitConverter.ToUInt32(bytes, payloadOffset + 56))
    let wrongCount = Array.copy bytes
    writeUInt32 wrongCount (payloadOffset + clipsOffset + 8 + 4) 0u
    rejectEmbedded "sample count mismatch" wrongCount
    let wrongOffset = Array.copy bytes
    writeUInt32 wrongOffset (payloadOffset + clipsOffset + 8) (uint32 (samplesOffset + 4))
    rejectEmbedded "sample offset mismatch" wrongOffset
    let shortBlock = Array.copy bytes
    writeUInt32 shortBlock (payloadOffset + 60) 2u
    rejectEmbedded "sample block coverage mismatch" shortBlock
    for value in [ Single.NaN; Single.PositiveInfinity; -0.1f; 1.1f ] do
        let bad = Array.copy bytes
        writeFloat bad (payloadOffset + samplesOffset) value
        rejectEmbedded "sample 0 out of range" bad

[<Fact>]
let ``parseEmbeddedMorphs accepts a manual-only library with aligned empty samples`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 2; "Sit", 1 |]
    let geometry, entryBase = sugmGeometry 1 []
    let bytes = embeddedIqm positions anims [| "Manual" |] 0 [| [||]; [||] |] geometry entryBase
    let embedded = Option.get (ActorAsset.parseEmbeddedMorphs bytes (Iqm.decode bytes))
    Assert.Equal(0, embedded.AutomaticCount)
    Assert.True(embedded.Playback.IsNone)
    let payloadOffset = embeddedPayloadOffset bytes
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, payloadOffset + 60))
    let samplesOffset = BitConverter.ToUInt32(bytes, payloadOffset + 56)
    Assert.Equal(0u, samplesOffset % 16u)
    let clipsOffset = int (BitConverter.ToUInt32(bytes, payloadOffset + 40))
    for i in 0 .. 1 do
        Assert.Equal(samplesOffset, BitConverter.ToUInt32(bytes, payloadOffset + clipsOffset + i * 8))
        Assert.Equal(0u, BitConverter.ToUInt32(bytes, payloadOffset + clipsOffset + i * 8 + 4))
    let badCount = Array.copy bytes
    writeUInt32 badCount (payloadOffset + 60) 1u
    rejectEmbedded "samples outside payload" badCount
    let badOffset = Array.copy bytes
    writeUInt32 badOffset (payloadOffset + clipsOffset) (samplesOffset + 4u)
    rejectEmbedded "zero-sample offset mismatch" badOffset

[<Fact>]
let ``parseEmbeddedMorphs validates geometry offsets records and finite values`` () =
    let positions = [| 0f; 0f; 0f;  1f; 0f; 0f |]
    let anims = [| "Idle", 1 |]
    let build (names: string array) (entries: (int * int * Vector3 * Vector3) list) =
        let geometry, entryBase = sugmGeometry 2 entries
        embeddedIqm positions anims names 0 [| [||] |] geometry entryBase
    let normalOnly = build [| "M" |] [ (0, 0, Vector3.Zero, Vector3(0f, 1f, 0f)) ]
    Assert.True((ActorAsset.parseEmbeddedMorphs normalOnly (Iqm.decode normalOnly)).IsSome)
    rejectEmbedded "control out of range" (build [| "M" |] [ (0, 5, Vector3(1f, 0f, 0f), Vector3.Zero) ])
    rejectEmbedded "non-finite data" (build [| "M" |] [ (0, 0, Vector3(Single.NaN, 0f, 0f), Vector3.Zero) ])
    let valid = build [| "M" |] [ (1, 0, Vector3(1f, 0f, 0f), Vector3.Zero) ]
    let payloadOffset = embeddedPayloadOffset valid
    let geometryOffset = int (BitConverter.ToUInt32(valid, payloadOffset + 44))
    let entryBase = int (BitConverter.ToUInt32(valid, payloadOffset + 52))
    let nonMonotone = Array.copy valid
    writeUInt32 nonMonotone (payloadOffset + geometryOffset + 4) 2u
    rejectEmbedded "offset table not monotonic" nonMonotone
    let badBounds = Array.copy valid
    writeUInt32 badBounds (payloadOffset + geometryOffset + 8) 2u
    rejectEmbedded "geometry length mismatch" badBounds
    let reserved = build [| "M" |] [ (0, 0, Vector3(1f, 0f, 0f), Vector3.Zero) ]
    let recordOffset = payloadOffset + geometryOffset + entryBase * 4
    let badReserved = Array.copy reserved
    writeUInt32 badReserved (recordOffset + 28) 1u
    rejectEmbedded "reserved word is non-zero" badReserved
    let ordered = build [| "A"; "B" |] [ (0, 0, Vector3(1f, 0f, 0f), Vector3.Zero); (0, 1, Vector3(2f, 0f, 0f), Vector3.Zero) ]
    let orderedPayloadOffset = embeddedPayloadOffset ordered
    let orderedGeometryOffset = int (BitConverter.ToUInt32(ordered, orderedPayloadOffset + 44))
    let orderedEntryBase = int (BitConverter.ToUInt32(ordered, orderedPayloadOffset + 52))
    let orderedRecordOffset = orderedPayloadOffset + orderedGeometryOffset + orderedEntryBase * 4
    let badOrder = Array.copy ordered
    writeUInt32 badOrder orderedRecordOffset 1u
    writeUInt32 badOrder (orderedRecordOffset + 32) 0u
    rejectEmbedded "not ascending by control" badOrder

[<Fact>]
let ``parseEmbeddedMorphs rejects overlapping sections header overlap and nonzero padding`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 1 |]
    let geometry, entryBase = sugmGeometry 1 []
    let bytes = embeddedIqm positions anims [| "M" |] 0 [| [||] |] geometry entryBase
    let payloadOffset = embeddedPayloadOffset bytes
    let namesOffset = int (BitConverter.ToUInt32(bytes, payloadOffset + 28))
    let geometryOffset = int (BitConverter.ToUInt32(bytes, payloadOffset + 44))
    let inHeader = Array.copy bytes
    writeUInt32 inHeader (payloadOffset + 28) 0u
    rejectEmbedded "names overlaps header" inHeader
    let overlapping = Array.copy bytes
    writeUInt32 overlapping (payloadOffset + 40) (uint32 namesOffset)
    rejectEmbedded "overlaps" overlapping
    let padding = Array.copy bytes
    writeUInt32 padding (payloadOffset + geometryOffset + 8) 1u
    rejectEmbedded "padding word 2 is non-zero" padding

[<Fact>]
let ``parseEmbeddedMorphs enforces the 128-control limit`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 1 |]
    let geometry, entryBase = sugmGeometry 1 []
    let names count = Array.init count (sprintf "M%d")
    let atLimit = embeddedIqm positions anims (names 128) 0 [| [||] |] geometry entryBase
    Assert.Equal(128, (Option.get (ActorAsset.parseEmbeddedMorphs atLimit (Iqm.decode atLimit))).Count)
    let overLimit = embeddedIqm positions anims (names 129) 0 [| [||] |] geometry entryBase
    rejectEmbedded "morph count out of range" overLimit

[<Fact>]
let ``sparse entry base pads on both sides of a boundary`` () =
    for v, expected in [3, 4u; 4, 8u] do
        let bytes, baseWord = sugmGeometry v []
        Assert.Equal(expected, uint32 baseWord)
        Assert.Equal(4 * int expected, bytes.Length)
        let pay = Array.zeroCreate<byte> Gpu.MorphPayloadBytes
        let slots = SlotMap<MorphSlot>(uint Gpu.MorphsMax)
        do Actor.packCombinedWeights slots.Slots 0 Gpu.MorphsMax (uint32 baseWord) pay Array.empty
        Assert.Equal(expected, BitConverter.ToUInt32(pay, 520))

// ── Morph row filter (spec 107 FR-004) ──

[<Fact>]
let ``morph filter combines case-insensitive search ownership and positive activity`` () =
    Assert.True(Inspector.morphMatches "joy" EditorState.AllControls false "Fcl_JOY" true 0.5f)
    Assert.True(Inspector.morphMatches "" EditorState.ManualControls false "Smile" false 0f)
    Assert.False(Inspector.morphMatches "" EditorState.ManualControls false "Fit" true 1f)
    Assert.True(Inspector.morphMatches "FIT" EditorState.AutomaticControls false "Fit" true 0f)
    Assert.False(Inspector.morphMatches "" EditorState.AutomaticControls true "Fit" true 0f)
    Assert.True(Inspector.morphMatches "" EditorState.ManualControls true "Smile" false 0.01f)
    Assert.False(Inspector.morphMatches "joy" EditorState.AllControls false "Smile" false 1f)

// ── Morph weight algebra (spec 037, US2; capacity extended by spec 107) ──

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
let ``morph slots keep one slot per name handle zero and high index and stay independent`` () =
    let a = morphSlots ()
    let b = morphSlots ()
    do Actor.setMorphWeight a Gpu.MorphsMax 127 0.0f
    Assert.Equal(1u, a.Count)                         // Add at zero holds a slot
    do Actor.setMorphWeight a Gpu.MorphsMax 127 2.0f
    Assert.Equal(1.0f, a.Slots.[0].Value.Weight)      // clamp, update in place
    do Actor.removeMorph a 127
    Assert.Equal(0u, a.Count)
    do Actor.removeMorph a 127                        // no-op
    do Actor.setMorphWeight a Gpu.MorphsMax 127 0.5f  // re-add
    Assert.Equal(1u, a.Count)
    do Actor.setMorphWeight b Gpu.MorphsMax 127 0.25f
    Assert.Equal(0.5f, a.Slots.[0].Value.Weight)
    Assert.Equal(0.25f, b.Slots.[0].Value.Weight)
    Assert.Equal(127, a.Slots.[0].Value.MorphIndex)
    Assert.ThrowsAny<Exception>(fun () -> Actor.setMorphWeight a Gpu.MorphsMax Gpu.MorphsMax 1.0f) |> ignore

[<Fact>]
let ``packMorphWeights with no morphs held pushes zeros and zero metadata`` () =
    let bytes = Array.zeroCreate<byte> Gpu.MorphPayloadBytes
    let slots = morphSlots ()
    do Actor.packMorphWeights slots.Slots 0 Gpu.MorphsMax 0u bytes
    let floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float32>(bytes.AsSpan())
    for i in 0 .. 127 do Assert.Equal(0.0f, floats.[i])
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 512))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 516))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 520))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 524))

[<Fact>]
let ``packMorphWeights places weights by index and writes count activity and entry base`` () =
    let bytes = Array.zeroCreate<byte> Gpu.MorphPayloadBytes
    let slots = morphSlots ()
    // Held out of index order, so a payload built in slot order would misplace them.
    do Actor.setMorphWeight slots 4 2 0.5f
    do Actor.setMorphWeight slots 4 0 1.0f
    do Actor.packMorphWeights slots.Slots 4 Gpu.MorphsMax 12u bytes
    let floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float32>(bytes.AsSpan())
    Assert.Equal(1.0f, floats.[0])
    Assert.Equal(0.0f, floats.[1])
    Assert.Equal(0.5f, floats.[2])
    Assert.Equal(0.0f, floats.[3])
    Assert.Equal(4u, BitConverter.ToUInt32(bytes, 512))
    Assert.Equal(1u, BitConverter.ToUInt32(bytes, 516))
    Assert.Equal(12u, BitConverter.ToUInt32(bytes, 520))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 524))

[<Fact>]
let ``packCombinedWeights clears unused lanes and computes activity after combining`` () =
    let bytes = Array.create<byte> Gpu.MorphPayloadBytes 0xFFuy
    let slots = morphSlots ()
    do Actor.setMorphWeight slots 128 127 0.25f
    do Actor.packCombinedWeights slots.Slots 128 Gpu.MorphsMax 40u bytes [| 0f |]
    let floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float32>(bytes.AsSpan())
    Assert.Equal(0.25f, floats.[127])
    Assert.Equal(0.0f, floats.[100])
    Assert.Equal(128u, BitConverter.ToUInt32(bytes, 512))
    Assert.Equal(1u, BitConverter.ToUInt32(bytes, 516))
    Assert.Equal(40u, BitConverter.ToUInt32(bytes, 520))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 524))
    do Actor.packCombinedWeights slots.Slots 0 Gpu.MorphsMax 0u bytes Array.empty
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 512))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 516))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 520))
    Assert.Equal(0u, BitConverter.ToUInt32(bytes, 524))

[<Fact>]
let ``warm full-capacity packing and playback allocate nothing`` () =
    let slots = morphSlots ()
    for i in 1 .. 127 do
        do Actor.setMorphWeight slots 128 i 0.5f
    let automatic = [| 0.5f |]
    let bytes = Array.zeroCreate<byte> Gpu.MorphPayloadBytes
    let pack () = packCombinedWeights slots.Slots 128 Gpu.MorphsMax 8u bytes automatic
    assertAllocatesNothing 100 1000 pack
    let clip = { Name = "Idle"; FirstFrame = 0; NumFrames = 1; FrameRate = 24f; Loop = true }
    let model = createModel (model [| 0f; 0f; 0f |] None [||] [||] [| clip |])
    let track = Some { AutomaticCount = 128; Samples = Array.create 128 0.25f; ClipOffsets = [| 0 |] }
    let output = Array.zeroCreate 128
    let pose = createPoseFrame model.Model
    let animSlots = SlotMap<AnimationSlot>(1u)
    animSlots.Add({ createSlot model.Model 0 true with Weight = 1.0f }) |> ignore
    let playback () = blendWithMorphs model animSlots.Slots pose track output
    assertAllocatesNothing 100 1000 playback
    Assert.Equal(0.25f, output.[127])

[<Fact>]
let ``Akane embedded morph geometry is smaller than the dense baseline`` () =
    let root = IO.Path.Combine(__SOURCE_DIRECTORY__, "../assets/actors/Akane")
    let bytes = IO.File.ReadAllBytes(IO.Path.Combine(root, "Akane.iqm"))
    let model = Iqm.decode bytes
    let embedded = Option.get (ActorAsset.parseEmbeddedMorphs bytes model)
    Assert.Equal(57, embedded.Count)
    Assert.Equal(19, embedded.AutomaticCount)
    Assert.True(embedded.GeometryLength < 5121280, sprintf "packed %d bytes should beat 5,121,280" embedded.GeometryLength)

// ── playClip fallback (spec 080, US1) ──

// An actor asset carrying `m`'s clips but no GPU mesh: `playClip` reads only the model and the id.
let private assetOf (id: string) (m: Iqm.Model) : ActorAsset.ActorAsset =
    { Id = id
      Name = id
      ModelPath = ""
      Bounds = { Min = Vector3.Zero; Max = Vector3.One }
      MotionBounds = ActorBounds.precompute m None
      Mesh = Unchecked.defaultof<Mesh.Mesh>
      Model = Actor.createModel m
      Morphs = None
      Portraits = None; SwayChains = [||]; DiagnosticMaterial = Unchecked.defaultof<Texture.Material> }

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
    let tracks = Some { AutomaticCount = 2; Samples = [| 0f; 0f; 0f; 1f; 1f; 1f |]; ClipOffsets = [| 0; 2 |] }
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
let ``flat sample block indexes every clip frame and automatic control`` () =
    let clips =
        [| { Name = "Idle"; FirstFrame = 0; NumFrames = 3; FrameRate = 24f; Loop = true }
           { Name = "Sit"; FirstFrame = 3; NumFrames = 2; FrameRate = 24f; Loop = false } |]
    let m = createModel (model [||] None [||] [||] clips)
    let frameCounts = [| 3; 2 |]
    let samples =
        [| for (clip, frames) in Array.indexed frameCounts do
            for frame in 0 .. frames - 1 do
                for control in 0 .. 1 do
                    yield float32 (clip * 10 + frame * 3 + control) / 100f |]
    let offsets = [| 0; 6 |]
    let playback : MorphPlayback = { AutomaticCount = 2; Samples = samples; ClipOffsets = offsets }
    let pose = createPoseFrame m.Model
    let output = Array.zeroCreate<float32> 2
    for clip in 0 .. 1 do
        for frame in 0 .. frameCounts.[clip] - 1 do
            let slots = slotMap [ slotOf clip (float32 frame) 1f 24f ]
            blendWithMorphs m slots.Slots pose (Some playback) output
            for control in 0 .. 1 do
                let index = offsets.[clip] + frame * 2 + control
                Assert.Equal<float32>(samples.[index], output.[control])
    let blended = slotMap [ slotOf 0 0f 1f 24f; slotOf 0 2f 1f 24f ]
    blendWithMorphs m blended.Slots pose (Some playback) output
    Assert.Equal<float32>(samples.[2], output.[0])
    Assert.Equal<float32>(samples.[3], output.[1])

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
        let tracks = Some { AutomaticCount = 1; Samples = data; ClipOffsets = [| 0 |] }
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
        let bytes = IO.File.ReadAllBytes iqm
        let m = Iqm.decode bytes
        let embedded = Option.get (ActorAsset.parseEmbeddedMorphs bytes m)
        let playback = Option.get embedded.Playback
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
let ``renderers size manual slots and automatic weights by their library`` () =
    let manual = { actorAsset "manual" with Morphs = Some { Names = Array.init 128 (sprintf "M%d"); Count = 128; Playback = None; EntryBase = 4u; Buffer = Unchecked.defaultof<_> } }
    let auto = { actorAsset "auto" with Morphs = Some { Names = [|"Fit"|]; Count = 1; Playback = Some { AutomaticCount = 1; Samples = [||]; ClipOffsets = [||] }; EntryBase = 4u; Buffer = Unchecked.defaultof<_> } }
    let none = actorAsset "none"
    let mutable m = ActorRender.create 0n manual
    Assert.Equal(128u, m.MorphSlots.Capacity)
    Assert.Equal(0, m.AutomaticWeights.Length)
    let mutable a = ActorRender.create 0n auto
    Assert.Equal(0u, a.MorphSlots.Capacity)
    Assert.Equal(1, a.AutomaticWeights.Length)
    let mutable autoRejected = false
    try ActorRender.setMorphWeight &a "Fit" 1f with _ -> autoRejected <- true
    Assert.True(autoRejected)
    let mutable n = ActorRender.create 0n none
    Assert.Equal(0u, n.MorphSlots.Capacity)
    Assert.Equal(0, n.AutomaticWeights.Length)
    Assert.Equal(n.BoneBuffer, n.MorphStorageBuffers.[0])
    Assert.Equal(Gpu.MorphPayloadBytes, m.MorphWeightBytes.Length)
    ActorRender.setMorphWeight &m "M0" 1f
    Assert.Equal(Some 1f, ActorRender.tryMorphWeight &m "M0")
    let mutable rebuilt = ActorRender.create 0n manual
    Assert.Equal(Some 0f, ActorRender.tryMorphWeight &rebuilt "M0")

[<Fact>]
let ``embedded library drives renderer automatic and manual weights`` () =
    let positions = [| 0f; 0f; 0f |]
    let anims = [| "Idle", 2 |]
    let geometry, entryBase = sugmGeometry 1 []
    let bytes = embeddedIqm positions anims [| "Fit"; "Smile" |] 1 [| [| 0.4f; 0.6f |] |] geometry entryBase
    let model = Iqm.decode bytes
    let embedded = Option.get (ActorAsset.parseEmbeddedMorphs bytes model)
    let morphs : ActorAsset.ActorMorphs =
        { Names = embedded.Names
          Count = embedded.Count
          Playback = embedded.Playback
          EntryBase = embedded.EntryBase
          Buffer = Unchecked.defaultof<_> }
    let asset = { actorAsset "embedded" with Model = Actor.createModel model; Morphs = Some morphs }
    let mutable r = ActorRender.create 0n asset
    Assert.Equal(1, r.AutomaticWeights.Length)
    Assert.Equal(0.4f, r.AutomaticWeights.[0])
    Assert.Equal(1u, r.MorphSlots.Capacity)
    ActorRender.setMorphWeight &r "Smile" 0.5f
    Assert.Equal(Some 0.5f, ActorRender.tryMorphWeight &r "Smile")
    let mutable rejected = false
    try ActorRender.setMorphWeight &r "Fit" 1f with _ -> rejected <- true
    Assert.True(rejected)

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
        packCombinedWeights r.MorphSlots.Slots 2 Gpu.MorphsMax 0u r.MorphWeightBytes r.AutomaticWeights
    assertAllocatesNothing 100 1000 simulate
    Assert.Equal(Gpu.MorphPayloadBytes,r.MorphWeightBytes.Length)
    Assert.Equal(0.4f,BitConverter.ToSingle(r.MorphWeightBytes,0))
    Assert.Equal(0.7f,BitConverter.ToSingle(r.MorphWeightBytes,4))
    Assert.Equal(2u,BitConverter.ToUInt32(r.MorphWeightBytes,512))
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
    let tracks = Some { AutomaticCount = 1; Samples = [| 0f; 0f; 0f; 0f; 0.4f; 1f; 1f; 1f; 1f; 1f; 0.6f; 0f |]; ClipOffsets = [| 0; 3; 6; 9 |] }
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

// ── spec 113 culled actors ──

[<Fact>]
let ``culled actors skip upload and draw while simulation continues and re-entry is current`` () =
    let mutable culled = ActorRender.create 0n (mixedAsset ())
    let mutable live = ActorRender.create 0n (mixedAsset ())
    culled.Culled <- true
    let dt = 1.0f / 24.0f
    let light = Unchecked.defaultof<Texture.Light>
    for _ in 1 .. 300 do
        ActorRender.simulate &culled dt true Matrix4x4.Identity Quaternion.Identity
        ActorRender.upload culled 0n
        ActorRender.draw culled 0n 0n { Cel = 0n; Outline = 0n } Matrix4x4.Identity Matrix4x4.Identity light
        ActorRender.simulate &live dt true Matrix4x4.Identity Quaternion.Identity
    Assert.True(culled.Culled)
    // Simulation continues while rejected: animation clock and automatic morph correction match live.
    Assert.Equal(live.AnimationSlots.Slots.[0].Value.Frame, culled.AnimationSlots.Slots.[0].Value.Frame)
    Assert.Equal(live.AutomaticWeights.[0], culled.AutomaticWeights.[0])
    // Re-entry leaves the current simulation state in place.
    culled.Culled <- false
    ActorRender.simulate &culled dt true Matrix4x4.Identity Quaternion.Identity
    ActorRender.simulate &live dt true Matrix4x4.Identity Quaternion.Identity
    Assert.Equal(live.AnimationSlots.Slots.[0].Value.Frame, culled.AnimationSlots.Slots.[0].Value.Frame)
    Assert.Equal(live.AutomaticWeights.[0], culled.AutomaticWeights.[0])

// ── actor appearance resolution (spec 132) ──

let private actorLibrary () : ShaderLibrary.ShaderLibrary =
    ShaderLibrary.empty
    |> ShaderLibrary.tryCreate "Anime" Surface.defaultActor
    |> Result.bind (fun library -> ShaderLibrary.tryCreate "Other" Surface.defaultActor library)
    |> function Ok library -> library | Error reason -> failwith reason

[<Fact>]
let ``an anime actor reference selects the actor appearance without resetting runtime state`` () =
    let asset = mixedAsset ()
    let mutable r = ActorRender.create 0n asset
    ActorRender.setMorphWeight &r "Smile" 0.7f
    ActorRender.simulate &r (1.0f / 24.0f) true (Matrix4x4.CreateTranslation(1.0f, 2.0f, 3.0f)) Quaternion.Identity
    let frame = r.AnimationSlots.Slots.[0].Value.Frame
    let local = Array.copy r.Pose.Local
    let world = Array.copy r.Pose.World
    let posedModel = r.PosedModel
    let normalMatrix = r.NormalMatrix
    let smile = ActorRender.tryMorphWeight &r "Smile"
    r.LocomotionClip <- "Idle"
    Assert.Equal(Some 0.7f, smile)
    let library = actorLibrary ()
    ActorRender.applyShader library (Some (Surface.ActorShaderReference "Anime")) &r
    let appearance = r.Appearance
    Assert.False appearance.Diagnostic
    Assert.True appearance.FaceLighting
    Assert.True appearance.Outlines
    Assert.Equal(Surface.ActorCel, ActorRender.surfaceTechnique r)
    Assert.True(ActorRender.faceLightingEnabled appearance)
    Assert.True(ActorRender.outlineEnabled appearance)
    Assert.Equal(frame, r.AnimationSlots.Slots.[0].Value.Frame)
    Assert.Equal<Matrix4x4 array>(local, r.Pose.Local)
    Assert.Equal<Matrix4x4 array>(world, r.Pose.World)
    Assert.Equal(posedModel, r.PosedModel)
    Assert.Equal(normalMatrix, r.NormalMatrix)
    Assert.Equal(smile, ActorRender.tryMorphWeight &r "Smile")
    Assert.Equal("Idle", r.LocomotionClip)
    Assert.True(obj.ReferenceEquals(asset, r.Asset))
    // The unassigned diagnostic presentation never draws outlines or face lighting and keeps runtime state.
    ActorRender.applyShader library None &r
    Assert.True r.Appearance.Diagnostic
    Assert.False r.Appearance.FaceLighting
    Assert.False r.Appearance.Outlines
    Assert.False(ActorRender.outlineEnabled r.Appearance)
    Assert.False(ActorRender.faceLightingEnabled r.Appearance)
    Assert.Equal(Surface.ActorCel, ActorRender.surfaceTechnique r)
    Assert.Equal(frame, r.AnimationSlots.Slots.[0].Value.Frame)
    Assert.Equal<Matrix4x4 array>(local, r.Pose.Local)
    Assert.Equal(smile, ActorRender.tryMorphWeight &r "Smile")
    // A static definition does not resolve for an actor and keeps the diagnostic appearance.
    ActorRender.applyShader library (Some (Surface.ActorShaderReference "Missing")) &r
    Assert.True r.Appearance.Diagnostic
    let staticLibrary =
        ShaderLibrary.empty
        |> ShaderLibrary.tryCreate "Standard" Surface.defaultStandard
        |> function Ok library -> library | Error reason -> failwith reason
    ActorRender.applyShader staticLibrary (Some (Surface.ActorShaderReference "Standard")) &r
    Assert.True r.Appearance.Diagnostic
    // An actor model without a face region still carries the same assignment appearance independently.
    let faceLess = actorAsset "aiko"
    let mutable noFace = ActorRender.create 0n faceLess
    ActorRender.applyShader library (Some (Surface.ActorShaderReference "Other")) &noFace
    Assert.False noFace.Appearance.Diagnostic
    Assert.True noFace.Appearance.FaceLighting
    Assert.True noFace.Appearance.Outlines
    Assert.True(ActorRender.outlineEnabled noFace.Appearance)
    Assert.True(ActorRender.faceLightingEnabled noFace.Appearance)
    Assert.Equal(Surface.ActorCel, ActorRender.surfaceTechnique noFace)

[<Fact>]
let ``appearance-only refresh updates sharing actors in place without rebuilding runtime state`` () =
    let previous =
        ShaderLibrary.empty
        |> ShaderLibrary.tryCreate "Other" Surface.defaultActor
        |> function Ok library -> library | Error reason -> failwith reason
    let next =
        previous
        |> ShaderLibrary.tryCreate "Anime" Surface.defaultActor
        |> function Ok library -> library | Error reason -> failwith reason
    let zone = Zone.create ()
    zone.Library <- previous
    let asset = mixedAsset ()
    let addActor (name: string) (shader: string) =
        let mutable renderer = ActorRender.create 0n asset
        do ActorRender.applyShader zone.Library (Some (Surface.ActorShaderReference shader)) &renderer
        ActorRender.setMorphWeight &renderer "Smile" 0.5f
        ActorRender.simulate &renderer (1.0f / 24.0f) true (Matrix4x4.CreateTranslation(2.0f, 0.0f, 0.0f)) Quaternion.Identity
        let handle = zone.Actors.Add { State = actorStateWithShader name (Some shader); Physics = None; Renderer = renderer }
        Entity.actorRef handle.Index handle.Generation
    let affected = addActor "Affected" "Anime"
    let inherited = addActor "Inherited" "Other"
    let mutable before = (zone.Actors.Get(Entity.handleOf affected)).Renderer
    let otherBefore = (zone.Actors.Get(Entity.handleOf inherited)).Renderer
    let frame = before.AnimationSlots.Slots.[0].Value.Frame
    let local = Array.copy before.Pose.Local
    let smile = ActorRender.tryMorphWeight &before "Smile"
    // Adding the actor definition updates only the actor that references it.
    Assert.True before.Appearance.Diagnostic
    zone.Library <- next
    Zone.refreshActorsChanged zone previous next
    let mutable after = (zone.Actors.Get(Entity.handleOf affected)).Renderer
    let otherAfter = (zone.Actors.Get(Entity.handleOf inherited)).Renderer
    Assert.False after.Appearance.Diagnostic
    Assert.True after.Appearance.FaceLighting
    Assert.True after.Appearance.Outlines
    Assert.True(ActorRender.outlineEnabled after.Appearance)
    Assert.True(obj.ReferenceEquals(before.Asset, after.Asset))
    Assert.Equal<Gpu.Buffer>(before.BoneBuffer, after.BoneBuffer)
    Assert.Equal<Gpu.Buffer array>(before.BoneStorageBuffers, after.BoneStorageBuffers)
    Assert.Equal<Gpu.Buffer array>(before.MorphStorageBuffers, after.MorphStorageBuffers)
    Assert.Equal(frame, after.AnimationSlots.Slots.[0].Value.Frame)
    Assert.Equal<Matrix4x4 array>(local, after.Pose.Local)
    Assert.Equal(before.PosedModel, after.PosedModel)
    Assert.Equal(before.NormalMatrix, after.NormalMatrix)
    Assert.Equal(smile, ActorRender.tryMorphWeight &after "Smile")
    Assert.Equal(before.LocomotionClip, after.LocomotionClip)
    Assert.Equal(otherBefore.Appearance, otherAfter.Appearance)
    Assert.True(obj.ReferenceEquals(otherBefore.Asset, otherAfter.Asset))
    Assert.Equal(otherBefore.AnimationSlots.Slots.[0].Value.Frame, otherAfter.AnimationSlots.Slots.[0].Value.Frame)

[<Fact>]
let ``diagnostic material override choice allocates nothing per draw`` () =
    let asset = actorAsset "aiko"
    let mutable r = ActorRender.create 0n asset
    ActorRender.applyShader ShaderLibrary.empty None &r
    Assert.True r.Appearance.Diagnostic
    match ActorRender.materialOverrideFor r.Appearance asset with
    | ValueSome _ -> ()
    | ValueNone -> Assert.Fail "expected the fixed diagnostic material override"
    TestSupport.assertAllocatesNothing 100 1000 (fun () ->
        match ActorRender.materialOverrideFor r.Appearance asset with
        | ValueSome _ -> ()
        | ValueNone -> failwith "expected the fixed diagnostic material override")
    match ActorRender.materialOverrideFor { r.Appearance with Diagnostic = false } asset with
    | ValueNone -> ()
    | ValueSome _ -> Assert.Fail "expected no material override for an assigned actor"
