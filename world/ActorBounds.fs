module ActorBounds

// Conservative actor visibility bounds (spec 113). One shared per-asset precompute turns the
// model's bind-space vertices and skin weights (plus embedded-morph displacement margins) into
// per-joint boxes; per frame the current pose's skinning matrices transform those boxes and the
// union AABB is expanded by the outline width. A static per-asset envelope cannot cover extended
// limbs, morphs, sway or outlines, so the bound is derived from the current pose every frame.
//
// Pure: names only Iqm, Actor, Gltf and System.Numerics — no GPU, no zone, no asset manager.

open System
open System.Numerics
open Actor

[<Struct>]
type Precomputed =
    { JointBounds : Gltf.Bounds array   // bind-space boxes; empty box iff Min > Max
      Certain : bool }                  // false when an enclosure cannot be guaranteed

let private emptyBounds : Gltf.Bounds =
    { Min = Vector3(Single.PositiveInfinity, Single.PositiveInfinity, Single.PositiveInfinity)
      Max = Vector3(Single.NegativeInfinity, Single.NegativeInfinity, Single.NegativeInfinity) }

let private finite (v : Vector3) : bool =
    Single.IsFinite v.X && Single.IsFinite v.Y && Single.IsFinite v.Z

/// Build per-joint bind-space boxes from the model's positions and weight arrays plus optional
/// per-vertex componentwise morph displacement margins. `Certain` is false whenever any vertex's
/// data cannot conservatively enclose its skinned position (missing/non-normalised weights,
/// out-of-range joints, non-finite data, or an empty model).
let precompute (model : Iqm.Model) (morphMargins : Vector3 array option) : Precomputed =
    let joints = model.Joints
    let vertexCount = model.Positions.Length / 3
    let boxes = Array.init joints.Length (fun _ -> emptyBounds)
    let margins =
        match morphMargins with
        | Some ms when ms.Length = vertexCount -> Some ms
        | _ -> None
    let mutable certain =
        joints.Length > 0 && vertexCount > 0
        && model.BlendIndices.IsSome && model.BlendWeights.IsSome
        && (match morphMargins with None -> true | Some ms -> ms.Length = vertexCount)
    match model.BlendIndices, model.BlendWeights with
    | Some blendIndices, Some blendWeights when blendIndices.Length = vertexCount * 4 && blendWeights.Length = vertexCount * 4 ->
        for v in 0 .. vertexCount - 1 do
            let p = Vector3(model.Positions.[v * 3], model.Positions.[v * 3 + 1], model.Positions.[v * 3 + 2])
            if not (finite p) then certain <- false else
            let margin =
                match margins with
                | Some ms ->
                    let m = ms.[v]
                    if finite m then Vector3(abs m.X, abs m.Y, abs m.Z)
                    else
                        certain <- false
                        Vector3.Zero
                | None -> Vector3.Zero
            let minV = p - margin
            let maxV = p + margin
            let mutable weightSum = 0
            let mutable anyWeight = false
            for i in 0 .. 3 do
                let w = int blendWeights.[v * 4 + i]
                weightSum <- weightSum + w
                if w > 0 then
                    anyWeight <- true
                    let j = int blendIndices.[v * 4 + i]
                    if j >= 0 && j < joints.Length then
                        boxes.[j] <-
                            { Min = Vector3.Min(boxes.[j].Min, minV)
                              Max = Vector3.Max(boxes.[j].Max, maxV) }
                    else
                        certain <- false
            if weightSum <> 255 || not anyWeight then certain <- false
    | _ -> certain <- false
    { JointBounds = boxes; Certain = certain }

/// Conservative world-space box around the current pose, expanded by `outlineWidth` on every
/// axis. `ValueNone` means the enclosure is uncertain (retain and report, never reject).
let worldBounds (pre : Precomputed) (pose : PoseFrame) (posedModel : Matrix4x4) (outlineWidth : float32) : Gltf.Bounds voption =
    if not pre.Certain || pre.JointBounds.Length <> pose.Skinning.Length || not (Single.IsFinite outlineWidth) then ValueNone else
    let boxes = pre.JointBounds
    let mutable minV = emptyBounds.Min
    let mutable maxV = emptyBounds.Max
    let mutable any = false
    let mutable ok = true
    let mutable j = 0
    while ok && j < boxes.Length do
        let b = boxes.[j]
        if b.Min.X <= b.Max.X then
            let m = pose.Skinning.[j] * posedModel
            let wb = Gltf.transformBounds m b
            if not (Gltf.boundsValid wb) then ok <- false
            else
                minV <- Vector3.Min(minV, wb.Min)
                maxV <- Vector3.Max(maxV, wb.Max)
                any <- true
        j <- j + 1
    if not ok || not any then ValueNone else
    let expanded : Gltf.Bounds =
        { Min = minV - Vector3(outlineWidth, outlineWidth, outlineWidth)
          Max = maxV + Vector3(outlineWidth, outlineWidth, outlineWidth) }
    if Gltf.boundsValid expanded then ValueSome expanded else ValueNone
