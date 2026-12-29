module PartMotion

// Pure part-motion validation, defaults, and pose math (spec 122). Depends only on
// `Entity` so it compiles immediately after the authored/runtime records it works on.

open System
open System.Numerics
open Entity

let private finiteVec (v: Vector3) : bool =
    Single.IsFinite v.X && Single.IsFinite v.Y && Single.IsFinite v.Z

/// Clamp an already-finite openness to [0, 1]. Non-finite input is rejected by callers.
let clamp01 (v: float) : float =
    if v <= 0.0 then 0.0
    elif v >= 1.0 then 1.0
    else v

/// Validate one authored definition. `0 < |degrees| < 180` keeps the signed turn and
/// shortest-path quaternion Slerp in agreement.
let validate (definition: PartMotionDefinition) : Result<unit, string> =
    match definition with
    | Slide offset ->
        if not (finiteVec offset) then Error "slide offset must be finite" else
        if offset.LengthSquared() <= 1e-12f then Error "slide offset must be non-zero" else
        Ok ()
    | Swing (axis, degrees) ->
        if not (finiteVec axis) then Error "swing axis must be finite" else
        if axis.LengthSquared() <= 1e-12f then Error "swing axis must be non-zero" else
        if not (Single.IsFinite degrees) then Error "swing degrees must be finite" else
        if degrees = 0.0f then Error "swing degrees must be non-zero" else
        if abs degrees >= 180.0f then Error "swing degrees must be between -180 and 180" else
        Ok ()

let defaultSlide : PartMotionDefinition = Slide Vector3.UnitX

let defaultSwing : PartMotionDefinition = Swing(Vector3.UnitY, 90.0f)

/// The absolute local target pose at an openness fraction, computed from the authored closed pose.
/// `a = 0` returns the closed transform exactly; `a = 1` returns the full definition exactly.
let targetPose (closed: Transform) (definition: PartMotionDefinition) (openness: float) : Transform =
    let a = float32 (clamp01 openness)
    if a = 0.0f then closed else
    match definition with
    | Slide offset ->
        { closed with Position = closed.Position + offset * a }
    | Swing (axis, degrees) ->
        let n = Vector3.Normalize axis
        let rotation = Quaternion.CreateFromAxisAngle(n, degrees * a * MathF.PI / 180.0f) * closed.Rotation
        { closed with Rotation = rotation }

/// Interpolate one motion step between captured poses; endpoints are exact.
let interpolate (start: Transform) (target: Transform) (t: float32) : Transform =
    if t <= 0.0f then start
    elif t >= 1.0f then target
    else
        { Position = Vector3.Lerp(start.Position, target.Position, t)
          Rotation = Quaternion.Slerp(start.Rotation, target.Rotation, t)
          Scale = Vector3.Lerp(start.Scale, target.Scale, t) }

let sameTransform (a: Transform) (b: Transform) : bool =
    a.Position = b.Position && a.Rotation = b.Rotation && a.Scale = b.Scale

/// Stored definition names with no matching live part name, in map order.
let unresolved (motions: Map<string, PartMotionDefinition>) (partNames: seq<string>) : string array =
    if motions.IsEmpty then [||] else
    let live = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    for name in partNames do live.Add name |> ignore
    [| for KeyValue (name, _) in motions do
         if not (live.Contains name) then yield name |]
