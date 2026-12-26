module Raycast

// Minimal screen-ray math for viewport picking (ported from ocaml-game's
// lib/editor/raycast.ml). Pure and headless-testable: a ray is built from the
// camera and a mouse position, then tested against axis-aligned boxes, planes,
// and segments. Uses System.Numerics (value types, no GC).

open System
open System.Numerics

[<Struct>]
type Ray =
    { Origin : Vector3
      Dir : Vector3 }

// Build a world-space ray through the pixel (x, y) in a w x h window. The aspect
// is taken from the camera (kept in sync with w/h each frame by GameplayScreen).
let rayFromScreen (camera: Camera.Camera) (w: float32) (h: float32) (x: float32) (y: float32) : Ray =
    let ndcX = (2.0f * x / w) - 1.0f
    let ndcY = 1.0f - (2.0f * y / h)
    let f = Camera.forward camera
    let r = Camera.right camera
    let u = Camera.up camera
    let tanHalf = MathF.Tan(camera.Fov / 2.0f)
    let dir =
        f + (r * (ndcX * tanHalf * camera.Aspect)) + (u * (ndcY * tanHalf))
    { Origin = camera.Position
      Dir = Vector3.Normalize(dir) }

// Intersect the ray with the plane through `point` with `normal`; returns the
// hit point, or None if parallel or behind the ray origin.
let planeIntersect (ray: Ray) (point: Vector3) (normal: Vector3) : Vector3 option =
    let denom = Vector3.Dot(ray.Dir, normal)
    if abs denom < 1e-8f then None else
    let t = Vector3.Dot(point - ray.Origin, normal) / denom
    if t < 0.0f then None
    else Some (ray.Origin + ray.Dir * t)

// Distance from the ray to the segment [a; b] (for gizmo-handle picking).
let raySegmentDistance (ray: Ray) (a: Vector3) (b: Vector3) : float32 =
    let w0 = ray.Origin - a
    let seg = b - a
    let dir = ray.Dir
    let a2 = Vector3.Dot(seg, seg)
    let b2 = Vector3.Dot(dir, dir)
    let c = Vector3.Dot(seg, dir)
    let d = Vector3.Dot(seg, w0)
    let e = Vector3.Dot(dir, w0)
    let denom = (a2 * b2) - (c * c)

    let segPoint (t: float32) = a + seg * t
    let dist (p: Vector3) (q: Vector3) = (p - q).Length()

    let originToSegment () =
        let t = if a2 < 1e-8f then 0.0f else max 0.0f (min 1.0f (d / a2))
        dist ray.Origin (segPoint t)

    if abs denom < 1e-8f then
        originToSegment ()
    else

    let t = (d * b2 - e * c) / denom
    let t = max 0.0f (min 1.0f t)
    let s = (t * c - e) / b2
    if s < 0.0f then
        originToSegment ()
    else
        dist (ray.Origin + dir * s) (segPoint t)

// Distance along a ray at which it first enters an axis-aligned box, or None if it misses.
let rayBoxDistance (ray: Ray) (minV: Vector3) (maxV: Vector3) : float32 option =
    let mutable tmin = 0.0f
    let mutable tmax = Single.PositiveInfinity
    let mutable misses = false
    let slab (origin: float32) (dir: float32) (lo: float32) (hi: float32) =
        if abs dir < 1e-8f then
            if origin < lo || origin > hi then misses <- true
        else
            let mutable t1 = (lo - origin) / dir
            let mutable t2 = (hi - origin) / dir
            if t1 > t2 then
                let tmp = t1
                t1 <- t2
                t2 <- tmp
            if t1 > tmin then tmin <- t1
            if t2 < tmax then tmax <- t2
    slab ray.Origin.X ray.Dir.X minV.X maxV.X
    slab ray.Origin.Y ray.Dir.Y minV.Y maxV.Y
    slab ray.Origin.Z ray.Dir.Z minV.Z maxV.Z
    if misses || tmax < tmin || tmax < 0.0f then None else Some tmin

// Distance along a ray at which it first enters a vertical capsule, or None. Used for
// editor picking of actors whose runtime mode has no body to raycast.
let rayCapsuleDistance (ray: Ray) (center: Vector3) (halfHeight: float32) (radius: float32) : float32 option =
    let uu = Vector3.Dot(ray.Dir, ray.Dir)
    if uu < 1e-8f then None else

    let a = center - Vector3(0.0f, halfHeight, 0.0f)
    let b = center + Vector3(0.0f, halfHeight, 0.0f)
    let seg = b - a
    let w0 = ray.Origin - a
    let uv = Vector3.Dot(ray.Dir, seg)
    let vv = Vector3.Dot(seg, seg)
    let uw = Vector3.Dot(ray.Dir, w0)
    let vw = Vector3.Dot(seg, w0)
    let denom = uu * vv - uv * uv
    let t =
        if abs denom < 1e-8f then 0.0f
        else max 0.0f ((uv * vw - vv * uw) / denom)
    let s =
        if vv < 1e-8f then 0.0f
        else max 0.0f (min 1.0f ((uv * t + vw) / vv))
    let t =
        if s <= 0.0f || s >= 1.0f then max 0.0f ((s * uv - uw) / uu)
        else t
    let offset = (ray.Origin + ray.Dir * t) - (a + seg * s)
    let distanceSquared = offset.LengthSquared()
    if distanceSquared > radius * radius then None
    else
    let entry = t - sqrt (max 0.0f (radius * radius - distanceSquared))
    Some (max 0.0f entry)
