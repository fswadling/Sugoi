module Actor

// Animation sampling + CPU skinning for IQM actors. The references delegate this
// to raylib; this is the genuinely new F# work for phase 3. Pure data/math — no
// GPU, no Zone dependency; the slot algebra and the blend operate on `core/SlotMap`,
// which is neither. `world/render/ActorRender.fs` owns the upload/draw side.

open System
open System.Buffers
open System.Numerics
open System.Runtime.InteropServices
open Iqm
open SlotMap

// The capacity of an actor's animation slots (spec 036). Eight is what the feature
// asks for: a base motion plus a small number of overlays.
[<Literal>]
let MaxAnimationSlots = 8

// Loaded actor: the parsed model plus the inverse bind-pose world matrices,
// computed once at load (the animation world matrix is composed with these).
type ActorModel =
    { Model : Iqm.Model
      InverseBind : Matrix4x4 array }

// One animation slot: a clip held by an actor, its own playback clock, and the
// weight that decides how much it contributes to the blended pose. `Frame`,
// `Weight` and `Enabled` are written in place — by the per-frame clock and by the
// weight setter — so no slot record is ever rebuilt.
[<Struct>]
type AnimationSlot =
    { AnimIndex : int
      mutable Frame : float32
      PlaybackFps : float32
      mutable Weight : float32
      Loop : bool
      mutable Enabled : bool }

// The per-frame pose: per-joint local, world, and skinning matrices, plus the blend's own
// translation, rotation and scale and the per-joint world rotation. The matrices are what the
// bone palette and the skinning use; the TRS is what a pass that rewrites a joint's *rotation*
// needs in order to recompose it (the sway, spec 091), and `WorldRotation` is that joint's world
// orientation composed from rotations — never decomposed out of a matrix, which is where the
// reference's own sway arithmetic went wrong. All seven arrays are allocated once and mutated in
// place each frame.
type PoseFrame =
    { Local : Matrix4x4 array
      World : Matrix4x4 array
      Skinning : Matrix4x4 array
      Translation : Vector3 array
      Rotation : Quaternion array
      Scale : Vector3 array
      WorldRotation : Quaternion array }

// ── matrix helpers ──

// Compose a local joint transform. System.Numerics is row-vector (`v * M`), so
// TRS is `S * R * T` (scale, then rotate, then translate), matching IQM's
// "output = (input*scale)*rotation + translation". Applying `T` only sets the
// translation row, so it is written directly instead of composed with a full
// multiply (this runs once per joint per frame).
let private localMatrix (t: Vector3) (r: Quaternion) (s: Vector3) : Matrix4x4 =
    let mutable m = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r)
    m.M41 <- t.X
    m.M42 <- t.Y
    m.M43 <- t.Z
    m

// ── construction ──

let createModel (model: Iqm.Model) : ActorModel =
    let n = model.Joints.Length
    let world = Array.zeroCreate<Matrix4x4> n
    for j in 0 .. n - 1 do
        let joint = model.Joints.[j]
        let local = localMatrix joint.Translate joint.Rotate joint.Scale
        // joints are assumed parent-before-child (standard IQM export order).
        world.[j] <- if joint.Parent >= 0 then local * world.[joint.Parent] else local

    let inverseBind = Array.zeroCreate<Matrix4x4> n
    for j in 0 .. n - 1 do
        let mutable result = Matrix4x4.Identity
        if not (Matrix4x4.Invert(world.[j], &result)) then
            failwithf "iqm: singular bind-pose matrix for joint %d" j
        inverseBind.[j] <- result

    { Model = model; InverseBind = inverseBind }

/// The index of the animation clip named `name`, or `ValueNone`. A loop rather than `Array.tryFindIndex`:
/// `setClipWeight` calls this per frame, and the closure `tryFindIndex` takes captures `name`, allocating on
/// every call (`specs/074`). A `voption` so the found answer does not allocate either.
let tryFindAnimIndex (m: ActorModel) (name: string) : int voption =
    let anims = m.Model.Anims
    let mutable found = ValueNone
    let mutable i = 0
    while found.IsNone && i < anims.Length do
        if anims.[i].Name = name then found <- ValueSome i
        i <- i + 1
    found

let createSlot (model: Iqm.Model) (animIndex: int) (loop: bool) : AnimationSlot =
    let anim = model.Anims.[animIndex]
    { AnimIndex = animIndex
      Frame = 0.0f
      PlaybackFps = if anim.FrameRate > 0.0f then anim.FrameRate else 24.0f
      Weight = 1.0f
      Loop = loop
      Enabled = true }

let createPoseFrame (model: Iqm.Model) : PoseFrame =
    let n = model.Joints.Length
    { Local = Array.zeroCreate<Matrix4x4> n
      World = Array.zeroCreate<Matrix4x4> n
      Skinning = Array.zeroCreate<Matrix4x4> n
      Translation = Array.zeroCreate<Vector3> n
      Rotation = Array.zeroCreate<Quaternion> n
      Scale = Array.zeroCreate<Vector3> n
      WorldRotation = Array.zeroCreate<Quaternion> n }

// ── animation clocks ──

// Advance the slot's frame clock in place. The per-frame hot path calls this
// through a byref so only the frame float is written, instead of rebuilding the
// whole AnimationSlot (and, transitively, Actor/ActorRender) records.
let advanceInPlace (m: ActorModel) (slot: byref<AnimationSlot>) (dt: float32) : unit =
    if slot.Enabled && slot.PlaybackFps > 0.0f && slot.AnimIndex >= 0 && slot.AnimIndex < m.Model.Anims.Length then
        let anim = m.Model.Anims.[slot.AnimIndex]
        if anim.NumFrames > 0 then
            let frame = slot.Frame + dt * slot.PlaybackFps
            let frameCount = float32 anim.NumFrames
            let frame =
                if slot.Loop then
                    let x = frame % frameCount
                    if x < 0.0f then x + frameCount else x
                else
                    Math.Clamp(frame, 0.0f, frameCount - 1.0f)
            slot.Frame <- frame

// Pure variant: copy the slot, advance it in place, and return the copy.
let advance (m: ActorModel) (slot: AnimationSlot) (dt: float32) : AnimationSlot =
    let mutable s = slot
    advanceInPlace m &s dt
    s

// Advance every held clip on its own clock (FR-009): each alive, enabled slot moves
// by its own rate and loop setting, independently of the others. Scans the slot map's
// span in place, so it allocates nothing. A zero-weight slot still advances — a zero
// weight removes its contribution, not its playback.
let advanceSlotsInPlace (m: ActorModel) (slots: Span<Slot<AnimationSlot>>) (dt: float32) : unit =
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then advanceInPlace m &slot.Value dt

// ── sampling ──

// Sample one joint's local transform from a pose's frame channels, overriding
// the bind-pose components for whichever channels the pose's channelmask sets.
let private sampleJoint (model: Iqm.Model) (p: Iqm.Pose) (joint: Iqm.Joint) (chanBase: int) : struct (Vector3 * Quaternion * Vector3) =
    let mutable tx = joint.Translate.X
    let mutable ty = joint.Translate.Y
    let mutable tz = joint.Translate.Z
    let mutable rx = joint.Rotate.X
    let mutable ry = joint.Rotate.Y
    let mutable rz = joint.Rotate.Z
    let mutable rw = joint.Rotate.W
    let mutable sx = joint.Scale.X
    let mutable sy = joint.Scale.Y
    let mutable sz = joint.Scale.Z

    let mutable c = 0
    for ch in 0 .. 9 do
        if (p.ChannelMask >>> ch) &&& 1 = 1 then
            let value = p.ChannelOffset.[ch] + float32 model.FrameChannels.[chanBase + c] * p.ChannelScale.[ch]
            match ch with
            | 0 -> tx <- value
            | 1 -> ty <- value
            | 2 -> tz <- value
            | 3 -> rx <- value
            | 4 -> ry <- value
            | 5 -> rz <- value
            | 6 -> rw <- value
            | 7 -> sx <- value
            | 8 -> sy <- value
            | 9 -> sz <- value
            | _ -> ()
            c <- c + 1

    struct (Vector3(tx, ty, tz), Quaternion(rx, ry, rz, rw), Vector3(sx, sy, sz))

// The integer frame window a clip is sampled at, from a playback position in frames:
// the two frames to interpolate (`f0`, `f1`) and the blend between them. Shared by the
// single-clip sampler and the blend, so both honour a clip's loop setting identically.
let private frameWindow (n: int) (frame: float32) (loop: bool) : struct (int * int * float32) =
    let frameCount = float32 n
    let cur =
        if loop then
            let x = frame % frameCount
            if x < 0.0f then x + frameCount else x
        else
            Math.Clamp(frame, 0.0f, frameCount - 1.0f)
    let f0 = int (MathF.Floor cur)
    let f1 = if f0 + 1 >= n then (if loop then 0 else f0) else f0 + 1
    struct (f0, f1, cur - float32 f0)

// One joint's interpolated local (translation, rotation, scale) for a clip, sampled
// between its two frames. The shared per-joint sampler: `samplePose` calls it once for
// one clip, `blendPose` calls it once per contributing slot.
let private sampleJointTRS (model: Iqm.Model) (anim: Iqm.Anim) (f0: int) (f1: int) (blend: float32) (j: int) : struct (Vector3 * Quaternion * Vector3) =
    let joint = model.Joints.[j]
    let p = model.Poses.[j]
    let chanBase = model.PoseChannelOffsets.[j]
    let chan0 = (anim.FirstFrame + f0) * model.NumFrameChannels + chanBase
    let chan1 = (anim.FirstFrame + f1) * model.NumFrameChannels + chanBase

    let struct (t0, r0, s0) = sampleJoint model p joint chan0
    let struct (t1, r1, s1) = sampleJoint model p joint chan1

    struct (Vector3.Lerp(t0, t1, blend), Quaternion.Slerp(r0, r1, blend), Vector3.Lerp(s0, s1, blend))

// Compose one joint's local/world/skinning matrices from its (translation, rotation,
// scale) and write them into `pose`. Joints are parent-before-child, so a child's
// parent world matrix is already written when it is composed.
let private composeJoint (m: ActorModel) (model: Iqm.Model) (j: int) (t: Vector3) (r: Quaternion) (s: Vector3) (pose: PoseFrame) : unit =
    let joint = model.Joints.[j]
    let local = localMatrix t r s
    let world = if joint.Parent >= 0 then local * pose.World.[joint.Parent] else local
    pose.Local.[j] <- local
    pose.World.[j] <- world
    pose.Skinning.[j] <- m.InverseBind.[j] * world
    pose.Translation.[j] <- t
    pose.Rotation.[j] <- r
    pose.Scale.[j] <- s
    // The joint's world rotation. `worldWorld = local * parentWorld`, and System.Numerics reverses
    // the product order in quaternions, so the parent's rotation multiplies from the left.
    pose.WorldRotation.[j] <- if joint.Parent >= 0 then Quaternion.Multiply(pose.WorldRotation.[joint.Parent], r) else r

/// Recompose every joint from the pose's stored translation/rotation/scale. Called after a pass that
/// rewrote some joints' `Rotation` (the sway, spec 091) so the change reaches `World`, `Skinning` and
/// the bone palette — the port's analogue of the reference re-running `UpdateModelAnimation`.
let composeAll (m: ActorModel) (pose: PoseFrame) : unit =
    for j in 0 .. m.Model.Joints.Length - 1 do
        composeJoint m m.Model j pose.Translation.[j] pose.Rotation.[j] pose.Scale.[j] pose

// Sample the pose of a single clip at a local animation frame (0 .. NumFrames-1) and
// write the per-joint local/world/skinning matrices into `pose`. Kept as the tested
// single-clip path (and `blendPose`'s reference for one slot at weight 1).
let samplePose (m: ActorModel) (animIndex: int) (frame: float32) (loop: bool) (pose: PoseFrame) : unit =
    if animIndex < 0 || animIndex >= m.Model.Anims.Length then () else
    let model = m.Model
    let anim = model.Anims.[animIndex]
    let n = anim.NumFrames
    if n <= 0 then () else

    let struct (f0, f1, blend) = frameWindow n frame loop
    for j in 0 .. model.Joints.Length - 1 do
        let struct (t, r, s) = sampleJointTRS model anim f0 f1 blend j
        composeJoint m model j t r s pose

// One contributing slot's frame window, computed once per blend rather than once per joint.
[<Struct>]
type private SlotWindow =
    { AnimIndex : int
      F0 : int
      F1 : int
      Blend : float32
      Weight : float32 }

type MorphPlayback =
    { AutomaticCount : int
      Samples : float32 array
      ClipOffsets : int array }

// The weighted average of every contributing clip, composed into `pose` (FR-003).
// Per joint: translations and scales are summed by weight and divided by the total,
// and rotations use an incremental slerp running average — the four components of two
// rotations cannot be averaged as plain numbers. A joint that no clip contributes to
// falls back to its bind-pose local, so an actor holding nothing stands in its rest
// pose (FR-008). Weights are relative, so only their proportions matter (FR-004).
// Accumulates in per-joint locals, so it allocates nothing (FR-012). Takes the slot map's
// span (a `Span`, as `Slots` yields) and only reads it. Each slot's frame window is
// precomputed once here, in a pooled scratch, rather than per joint (F-23).
let blendWithMorphs (m: ActorModel) (slots: Span<Slot<AnimationSlot>>) (pose: PoseFrame) (tracks: MorphPlayback option) (output: float32 array) : unit =
    let model = m.Model

    // ── each contributing slot's frame window, once per blend ──
    let windows = ArrayPool<SlotWindow>.Shared.Rent MaxAnimationSlots
    try

    let mutable windowCount = 0
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let s = &slot.Value
            if s.Enabled && s.Weight > 0.0f && s.AnimIndex >= 0 && s.AnimIndex < model.Anims.Length then
                let anim = model.Anims.[s.AnimIndex]
                if anim.NumFrames > 0 then
                    let struct (f0, f1, blend) = frameWindow anim.NumFrames s.Frame s.Loop
                    windows.[windowCount] <- { AnimIndex = s.AnimIndex; F0 = f0; F1 = f1; Blend = blend; Weight = s.Weight }
                    windowCount <- windowCount + 1

    // Silent clips still contribute to the skeletal denominator.
    match tracks with
    | None -> ()
    | Some playback ->
        let n = playback.AutomaticCount
        for i in 0 .. n - 1 do
            let mutable sum = 0.0
            let mutable total = 0.0
            for k in 0 .. windowCount - 1 do
                let w = windows.[k]
                let blockOffset = playback.ClipOffsets.[w.AnimIndex]
                let a = playback.Samples.[blockOffset + w.F0 * n + i]
                let b = playback.Samples.[blockOffset + w.F1 * n + i]
                sum <- sum + float w.Weight * float (a + w.Blend * (b - a))
                total <- total + float w.Weight
            output.[i] <- if total > 0.0 then Math.Clamp(float32 (sum / total), 0f, 1f) else 0f

    for j in 0 .. model.Joints.Length - 1 do
        let mutable translationSum = Vector3.Zero
        let mutable scaleSum = Vector3.Zero
        let mutable rotation = Quaternion.Identity
        let mutable rotationWeight = 0.0f
        let mutable active = false

        for k in 0 .. windowCount - 1 do
            let window = windows.[k]
            let anim = model.Anims.[window.AnimIndex]
            let struct (t, r, sc) = sampleJointTRS model anim window.F0 window.F1 window.Blend j
            let w = window.Weight
            translationSum <- translationSum + t * w
            scaleSum <- scaleSum + sc * w
            if not active then
                rotation <- r
                rotationWeight <- w
                active <- true
            else
                let nextWeight = rotationWeight + w
                rotation <- Quaternion.Slerp(rotation, r, w / nextWeight)
                rotationWeight <- nextWeight

        if active then
            let invWeight = 1.0f / rotationWeight
            composeJoint m model j (translationSum * invWeight) rotation (scaleSum * invWeight) pose
        else
            let joint = model.Joints.[j]
            composeJoint m model j joint.Translate joint.Rotate joint.Scale pose

    finally
        ArrayPool<SlotWindow>.Shared.Return windows

let blendPose m (slots: Span<Slot<AnimationSlot>>) pose =
    blendWithMorphs m slots pose None Array.empty

// ── slot set algebra ──

// The array index of the alive slot holding a clip, or -1 when the actor holds none.
let private slotIndexOf (slots: SlotMap<AnimationSlot>) (animIndex: int) : int =
    let span = slots.Slots
    let mutable found = -1
    for i in 0 .. span.Length - 1 do
        if found < 0 then
            let slot = span.[i]
            if slot.Alive && slot.Value.AnimIndex = animIndex then found <- i
    found

// Set a clip's weight, adding the clip to the actor's set when it is not already held
// (FR-005, FR-007). The weight is clamped to 0..1 (FR-006) and the slot enabled; adding
// past `MaxAnimationSlots` raises through `SlotMap.Add` (FR-002), and a clip index the
// asset does not define raises.
let setSlotWeight (m: ActorModel) (slots: SlotMap<AnimationSlot>) (animIndex: int) (weight: float32) : unit =
    if animIndex < 0 || animIndex >= m.Model.Anims.Length then
        failwithf "animation slot: clip index %d is out of range (the asset has %d clips)" animIndex m.Model.Anims.Length

    let clamped = Math.Clamp(weight, 0.0f, 1.0f)
    let index = slotIndexOf slots animIndex
    if index >= 0 then
        let span = slots.Slots
        let slot = &span.[index]
        slot.Value.Weight <- clamped
        slot.Value.Enabled <- true
    else
        slots.Add({ createSlot m.Model animIndex true with Weight = clamped }) |> ignore

// Remove the clip's slot from the actor's set; a no-op when it holds none for it (FR-015).
let removeSlot (slots: SlotMap<AnimationSlot>) (animIndex: int) : unit =
    let index = slotIndexOf slots animIndex
    if index >= 0 then
        let slot = slots.Slots.[index]
        slots.Free { Index = uint32 index; Generation = slot.Generation }

// ── morph set algebra (spec 037) ──

// One morph slot: a morph the actor weighs, with a mutable weight. There is no `Enabled`
// flag — a weight of 0 already means "contributes nothing", and a morph has no clock to gate.
[<Struct>]
type MorphSlot =
    { MorphIndex : int
      mutable Weight : float32 }

// The array index of the alive slot holding a morph, or -1 when the actor holds none.
let morphSlotIndexOf (slots: SlotMap<MorphSlot>) (morphIndex: int) : int =
    let span = slots.Slots
    let mutable found = -1
    for i in 0 .. span.Length - 1 do
        if found < 0 then
            let slot = span.[i]
            if slot.Alive && slot.Value.MorphIndex = morphIndex then found <- i
    found

// Set a morph's weight, adding the morph to the actor's set when it is not already held
// (FR-005, FR-007). The weight is clamped to 0..1; a morph index outside the asset's morphs
// raises, and adding past the maximum raises through `SlotMap.Add` (FR-006).
let setMorphWeight (slots: SlotMap<MorphSlot>) (morphCount: int) (morphIndex: int) (weight: float32) : unit =
    if morphIndex < 0 || morphIndex >= morphCount then
        failwithf "morph slot: morph index %d is out of range (the asset has %d morphs)" morphIndex morphCount

    let clamped = Math.Clamp(weight, 0.0f, 1.0f)
    let index = morphSlotIndexOf slots morphIndex
    if index >= 0 then
        let span = slots.Slots
        let slot = &span.[index]
        slot.Value.Weight <- clamped
    else
        slots.Add({ MorphIndex = morphIndex; Weight = clamped }) |> ignore

// Remove the morph's slot from the actor's set; a no-op when it holds none for it (FR-009).
let removeMorph (slots: SlotMap<MorphSlot>) (morphIndex: int) : unit =
    let index = morphSlotIndexOf slots morphIndex
    if index >= 0 then
        let slot = slots.Slots.[index]
        slots.Free { Index = uint32 index; Generation = slot.Generation }

// Pack an actor's combined morph payload (spec 107): 128 physical weight lanes (512 bytes)
// followed by uvec4 metadata at byte 512 — count, activity (any final weight > 0), the
// sparse entry base B in words and zero. Indexing weights by morph index makes the sum
// order-independent (FR-005). Reuses `bytes`, so the per-frame path allocates nothing (FR-012).
let packCombinedWeights (slots: Span<Slot<MorphSlot>>) (morphCount: int) (capacity: int) (entryBase: uint32) (bytes: byte array) (automatic: float32 array) : unit =
    if capacity > Gpu.MorphsMax then invalidArg "capacity" (sprintf "morph capacity %d exceeds %d" capacity Gpu.MorphsMax)
    if bytes.Length < Gpu.MorphPayloadBytes then invalidArg "bytes" (sprintf "morph payload is %d bytes, expected %d" bytes.Length Gpu.MorphPayloadBytes)
    Array.Clear(bytes, 0, bytes.Length)
    let floats = MemoryMarshal.Cast<byte, float32>(bytes.AsSpan())
    for i in 0 .. slots.Length - 1 do
        let slot = slots.[i]
        let index = slot.Value.MorphIndex
        if slot.Alive && index >= 0 && index < morphCount && index < capacity then
            floats.[index] <- slot.Value.Weight
    if automatic.Length > 0 then
        Buffer.BlockCopy(automatic, 0, bytes, 0, min automatic.Length capacity * 4)
    let mutable active = 0u
    for i in 0 .. min morphCount capacity - 1 do
        if floats.[i] > 0.0f then active <- 1u
    let words = MemoryMarshal.Cast<byte, uint32>(bytes.AsSpan())
    let metadataWord = Gpu.MorphsMax
    words.[metadataWord] <- uint32 morphCount
    words.[metadataWord + 1] <- active
    words.[metadataWord + 2] <- entryBase
    words.[metadataWord + 3] <- 0u

// Manual-only packing, used where there is no automatic prefix (tests and direct callers).
let packMorphWeights (slots: Span<Slot<MorphSlot>>) (morphCount: int) (capacity: int) (entryBase: uint32) (bytes: byte array) : unit =
    packCombinedWeights slots morphCount capacity entryBase bytes Array.empty
