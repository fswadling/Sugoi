module CameraTests

open Xunit
open System.Numerics
open Camera

[<Fact>]
let ``orbit preserves the target distance`` () =
    let c = Camera.create (Vector3(0.0f, 0.0f, 10.0f)) Vector3.Zero
    let before = (c.Position - c.Target).Length()
    let mutable c' = c
    Camera.orbit &c' 0.3f -0.2f
    let after = (c'.Position - c'.Target).Length()
    Assert.True(abs (before - after) < 1e-4f)

[<Fact>]
let ``pan moves position and target together`` () =
    let c = Camera.create (Vector3(1.0f, 2.0f, 3.0f)) Vector3.Zero
    let mutable c' = c
    Camera.pan &c' (Vector3(0.5f, -1.0f, 0.0f))
    Assert.Equal(Vector3(1.5f, 1.0f, 3.0f), c'.Position)
    Assert.Equal(Vector3(0.5f, -1.0f, 0.0f), c'.Target)

// ── frustum math (spec 113) ──

let private box (minV : Vector3) (maxV : Vector3) : Gltf.Bounds =
    { Min = minV; Max = maxV }

let private boxAt (center : Vector3) (half : float32) : Gltf.Bounds =
    box (center - Vector3(half, half, half)) (center + Vector3(half, half, half))

/// Axis-aligned cube frustum [-1, 1]^3 for exact plane/tolerance cases.
let private cubeFrustum () : Camera.Frustum =
    let plane nx ny nz offset = { Normal = Vector3(nx, ny, nz); Offset = offset }
    { Left = plane 1.0f 0.0f 0.0f 1.0f
      Right = plane -1.0f 0.0f 0.0f 1.0f
      Bottom = plane 0.0f 1.0f 0.0f 1.0f
      Top = plane 0.0f -1.0f 0.0f 1.0f
      Near = plane 0.0f 0.0f 1.0f 1.0f
      Far = plane 0.0f 0.0f -1.0f 1.0f }

[<Fact>]
let ``frustum retains boxes inside, touching, surrounding and crossing the view`` () =
    let f = cubeFrustum ()
    Assert.True(Camera.intersectsBox f (box (Vector3(-0.5f)) (Vector3(0.5f))))
    // Touching the right face: max signed distance is exactly 0.
    Assert.True(Camera.intersectsBox f (box (Vector3(1.0f, -0.5f, -0.5f)) (Vector3(2.0f, 0.5f, 0.5f))))
    // Surrounding the whole frustum and containing the camera; no corner is inside the cubes.
    Assert.True(Camera.intersectsBox f (box (Vector3(-2.0f)) (Vector3(2.0f))))
    // Crossing the cube with every corner outside it (y/z at +/-2).
    Assert.True(Camera.intersectsBox f (box (Vector3(-2.0f, -2.0f, -2.0f)) (Vector3(0.5f, 2.0f, 2.0f))))

[<Fact>]
let ``frustum tolerance retains near-boundary boxes and rejects clear outsiders`` () =
    let f = cubeFrustum ()
    let justOutside = Camera.frustumTolerance * 0.5f
    let clearOutside = Camera.frustumTolerance * 2.0f
    // Right face at x = 1: a box whose nearest face sits just outside 1.
    Assert.True(Camera.intersectsBox f (box (Vector3(1.0f + justOutside, -0.5f, -0.5f)) (Vector3(2.0f, 0.5f, 0.5f))))
    Assert.False(Camera.intersectsBox f (box (Vector3(1.0f + clearOutside, -0.5f, -0.5f)) (Vector3(2.0f, 0.5f, 0.5f))))

[<Fact>]
let ``frustum rejects boxes wholly outside each cube plane`` () =
    let f = cubeFrustum ()
    let small c = boxAt c 0.25f
    Assert.False(Camera.intersectsBox f (small (Vector3(-2.0f, 0.0f, 0.0f))))
    Assert.False(Camera.intersectsBox f (small (Vector3(2.0f, 0.0f, 0.0f))))
    Assert.False(Camera.intersectsBox f (small (Vector3(0.0f, -2.0f, 0.0f))))
    Assert.False(Camera.intersectsBox f (small (Vector3(0.0f, 2.0f, 0.0f))))
    Assert.False(Camera.intersectsBox f (small (Vector3(0.0f, 0.0f, -2.0f))))
    Assert.False(Camera.intersectsBox f (small (Vector3(0.0f, 0.0f, 2.0f))))

[<Fact>]
let ``camera frustum rejects boxes outside all six viewing sides and keeps the centre`` () =
    let c = Camera.create Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let f = Camera.frustum (Camera.viewProjection c)
    Assert.True(Camera.intersectsBox f (boxAt (Vector3(0.0f, 0.0f, -5.0f)) 0.5f))
    Assert.False(Camera.intersectsBox f (boxAt (Vector3(-20.0f, 0.0f, -5.0f)) 1.0f))
    Assert.False(Camera.intersectsBox f (boxAt (Vector3(20.0f, 0.0f, -5.0f)) 1.0f))
    Assert.False(Camera.intersectsBox f (boxAt (Vector3(0.0f, 20.0f, -5.0f)) 1.0f))
    Assert.False(Camera.intersectsBox f (boxAt (Vector3(0.0f, -20.0f, -5.0f)) 1.0f))
    Assert.False(Camera.intersectsBox f (boxAt (Vector3(0.0f, 0.0f, 1.0f)) 1.0f))
    Assert.False(Camera.intersectsBox f (boxAt (Vector3(0.0f, 0.0f, -1100.0f)) 1.0f))

[<Fact>]
let ``frustum membership follows viewport aspect, field of view, near and far`` () =
    let c = Camera.create Vector3.Zero (Vector3(0.0f, 0.0f, -1.0f))
    let b = boxAt (Vector3(4.0f, 0.0f, -5.0f)) 0.25f
    let wide = Camera.frustum (Camera.viewProjection c)
    Assert.True(Camera.intersectsBox wide b)
    let narrow = { c with Aspect = 1.0f }
    let narrowF = Camera.frustum (Camera.viewProjection narrow)
    Assert.False(Camera.intersectsBox narrowF b)
    // Narrower FOV at x = 2 falls outside; wider FOV keeps it.
    let target = boxAt (Vector3(3.0f, 0.0f, -5.0f)) 0.25f
    let narrowFov = { c with Fov = System.MathF.PI / 6.0f }
    Assert.True(Camera.intersectsBox (Camera.frustum (Camera.viewProjection c)) target)
    Assert.False(Camera.intersectsBox (Camera.frustum (Camera.viewProjection narrowFov)) target)
    // Near/far clipping changes membership of a box at z = -50.
    let distant = boxAt (Vector3(0.0f, 0.0f, -50.0f)) 0.25f
    Assert.True(Camera.intersectsBox (Camera.frustum (Camera.viewProjection c)) distant)
    Assert.False(Camera.intersectsBox (Camera.frustum (Camera.viewProjection { c with Near = 60.0f })) distant)
    Assert.False(Camera.intersectsBox (Camera.frustum (Camera.viewProjection { c with Far = 40.0f })) distant)
