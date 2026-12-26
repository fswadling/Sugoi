module Camera

// Look-at orbit camera (ported from ocaml-game/lib/camera.ml). A position +
// target + up, with a derived forward/right/up basis and view/projection
// matrices built from System.Numerics.

open System
open System.Numerics

[<Struct>]
type Camera =
    { mutable Position : Vector3
      mutable Target : Vector3
      Up : Vector3
      Fov : float32
      mutable Aspect : float32
      Near : float32
      Far : float32 }

let create (position: Vector3) (target: Vector3) : Camera =
    { Position = position
      Target = target
      Up = Vector3.UnitY
      Fov = MathF.PI / 3.0f
      Aspect = 16.0f / 9.0f
      Near = 0.1f
      Far = 1000.0f }

let forward (c: Camera) : Vector3 = Vector3.Normalize(c.Target - c.Position)
let right (c: Camera) : Vector3 = Vector3.Normalize(Vector3.Cross(forward c, c.Up))
let up (c: Camera) : Vector3 = Vector3.Cross(right c, forward c)

let view (c: Camera) : Matrix4x4 = Matrix4x4.CreateLookAt(c.Position, c.Target, c.Up)
let proj (c: Camera) : Matrix4x4 = Matrix4x4.CreatePerspectiveFieldOfView(c.Fov, c.Aspect, c.Near, c.Far)
let viewProjection (c: Camera) : Matrix4x4 = view c * proj c

// ── frustum math ──

/// A half-space; a point is inside when `dot(Normal, p) + Offset >= 0`.
[<Struct>]
type Plane =
    { Normal : Vector3
      Offset : float32 }

/// The six world-space viewing planes extracted from the camera's view-projection.
[<Struct>]
type Frustum =
    { Left : Plane
      Right : Plane
      Top : Plane
      Bottom : Plane
      Near : Plane
      Far : Plane }

/// World-space rounding allowance (planes are normalized, so offsets/radii are distances).
let frustumTolerance : float32 = 1e-3f

let private plane (nx : float32) (ny : float32) (nz : float32) (offset : float32) : Plane =
    let n = Vector3(nx, ny, nz)
    let length = n.Length()
    if length > 0.0f then { Normal = n / length; Offset = offset / length }
    else { Normal = n; Offset = offset }

/// Extract the six planes of the row-vector view-projection (System.Numerics depth in [0, 1]).
let frustum (m : Matrix4x4) : Frustum =
    { Left = plane (m.M11 + m.M14) (m.M21 + m.M24) (m.M31 + m.M34) (m.M41 + m.M44)
      Right = plane (m.M14 - m.M11) (m.M24 - m.M21) (m.M34 - m.M31) (m.M44 - m.M41)
      Bottom = plane (m.M12 + m.M14) (m.M22 + m.M24) (m.M32 + m.M34) (m.M42 + m.M44)
      Top = plane (m.M14 - m.M12) (m.M24 - m.M22) (m.M34 - m.M32) (m.M44 - m.M42)
      Near = plane m.M13 m.M23 m.M33 m.M43
      Far = plane (m.M14 - m.M13) (m.M24 - m.M23) (m.M34 - m.M33) (m.M44 - m.M43) }

let private planeOutside (center : Vector3) (extent : Vector3) (p : Plane) : bool =
    let maxDistance =
        Vector3.Dot(p.Normal, center) + p.Offset
        + abs p.Normal.X * extent.X + abs p.Normal.Y * extent.Y + abs p.Normal.Z * extent.Z
    maxDistance < -frustumTolerance

/// Conservative box-vs-frustum test: reject only when the box lies wholly outside one plane
/// (touching, intersecting, containing/surrounding and invalid boxes are retained).
let intersectsBox (f : Frustum) (b : Gltf.Bounds) : bool =
    if not (Gltf.boundsValid b) then true else
    let center = (b.Min + b.Max) * 0.5f
    let extent = (b.Max - b.Min) * 0.5f
    not (planeOutside center extent f.Left || planeOutside center extent f.Right
         || planeOutside center extent f.Top || planeOutside center extent f.Bottom
         || planeOutside center extent f.Near || planeOutside center extent f.Far)

// Look: yaw around the up axis + pitch around the right axis, rotating the
// target about the camera position (the position stays fixed; distance is
// preserved). Mutates the camera in place.
let orbit (c: byref<Camera>) (yaw: float32) (pitch: float32) : unit =
    let offset = c.Target - c.Position
    let r = right c
    let u = up c
    let yawQ = Quaternion.CreateFromAxisAngle(u, yaw)
    let pitchQ = Quaternion.CreateFromAxisAngle(r, pitch)
    let q = Quaternion.Concatenate(yawQ, pitchQ)
    let offset' = Vector3.Transform(offset, q)
    c.Target <- c.Position + offset'

// Pan/fly: move position and target together by a world-space delta. Mutates the
// camera in place.
let pan (c: byref<Camera>) (delta: Vector3) : unit =
    c.Position <- c.Position + delta
    c.Target <- c.Target + delta
