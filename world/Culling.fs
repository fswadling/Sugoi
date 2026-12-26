module Culling

// Conservative per-object culling decisions (spec 113). A frustum option of `ValueNone` means
// culling is disabled: every object is retained without any bound test. A valid box wholly
// outside a plane is `Cull`; invalid or unavailable enclosures are `RetainUncertain` (drawn and
// counted as uncertain, never rejected).

open System.Numerics

[<Struct>]
type Decision =
    | Retain
    | RetainUncertain
    | Cull

let decideBox (frustum : Camera.Frustum voption) (bounds : Gltf.Bounds) : Decision =
    match frustum with
    | ValueNone -> Retain
    | ValueSome f ->
    if not (Gltf.boundsValid bounds) then RetainUncertain
    elif Camera.intersectsBox f bounds then Retain
    else Cull

let decideActor
    (frustum : Camera.Frustum voption)
    (precomputed : ActorBounds.Precomputed)
    (pose : Actor.PoseFrame)
    (posedModel : Matrix4x4)
    (outlineWidth : float32) : Decision =
    match frustum with
    | ValueNone -> Retain
    | ValueSome f ->
    let bounds = ActorBounds.worldBounds precomputed pose posedModel outlineWidth
    match bounds with
    | ValueNone -> RetainUncertain
    | ValueSome b -> if Camera.intersectsBox f b then Retain else Cull
