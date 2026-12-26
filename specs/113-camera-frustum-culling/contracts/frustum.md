# Contract: Frustum math and bounds transform

**Feature**: `113-camera-frustum-culling` | **Date**: 2026-12-26

## Plane convention

`Camera.Plane = { Normal : Vector3; Offset : float32 }` is the half-space

```
dot(Normal, p) + Offset >= 0   is inside
```

`Camera.Frustum` has six named fields `Left`, `Right`, `Top`, `Bottom`, `Near`, `Far` (no array).
Plane normals are normalized to unit length so `Offset` and the box radius are world distances. A
degenerate plane with a zero normal is left as extracted (the test then treats it as always
inside); valid camera projections never produce one.

## Extraction (`Camera.frustum viewProjection`)

System.Numerics uses row-vector matrices: for `M = view * proj` and point `p = (x,y,z)`, clip
components are

```
x_c = x*M11 + y*M21 + z*M31 + M41
y_c = x*M12 + y*M22 + z*M32 + M42
z_c = x*M13 + y*M23 + z*M33 + M43
w_c = x*M14 + y*M24 + z*M34 + M44
```

System.Numerics' perspective projection maps depth to `z ∈ [0, 1]`. The six inside inequalities
and their unnormalized `(Normal, Offset)` are:

| Plane | Inside condition | Normal | Offset |
|---|---|---|---|
| Left | `x_c + w_c >= 0` | `(M11+M14, M21+M24, M31+M34)` | `M41+M44` |
| Right | `w_c - x_c >= 0` | `(M14-M11, M24-M21, M34-M31)` | `M44-M41` |
| Bottom | `y_c + w_c >= 0` | `(M12+M14, M22+M24, M32+M34)` | `M42+M44` |
| Top | `w_c - y_c >= 0` | `(M14-M12, M24-M22, M34-M32)` | `M44-M42` |
| Near | `z_c >= 0` | `(M13, M23, M33)` | `M43` |
| Far | `w_c - z_c >= 0` | `(M14-M13, M24-M23, M34-M33)` | `M44-M43` |

Each plane is normalized by `1 / |Normal|` when `|Normal| > 0`.

## Box test (`Camera.intersectsBox frustum bounds`)

Let `center = (Min + Max) / 2`, `extent = (Max - Min) / 2`.

1. If `Gltf.boundsValid bounds` is false, return `true` (retain; a separate decision reports it
   as uncertain).
2. For each plane:
   ```
   maxDistance = dot(Normal, center) + Offset
               + |Normal.X| * extent.X + |Normal.Y| * extent.Y + |Normal.Z| * extent.Z
   if maxDistance < -frustumTolerance then return false
   ```
3. Return `true`.

`frustumTolerance = 1e-3` world units. Touching (`maxDistance = 0`), intersecting, boxes
containing the camera and boxes surrounding the whole view all return `true`. The test rejects
only a box wholly outside at least one plane; a box intersecting the view with no corner inside
returns `true`.

## Affine bounds transform (`Gltf.transformBounds matrix bounds`)

```
center = (Min + Max) / 2
extent = (Max - Min) / 2
center' = Vector3.Transform(center, matrix)
half.X = |M11|*extent.X + |M21|*extent.Y + |M31|*extent.Z
half.Y = |M12|*extent.X + |M22|*extent.Y + |M32|*extent.Z
half.Z = |M13|*extent.X + |M23|*extent.Y + |M33|*extent.Z
result = { Min = center' - half; Max = center' + half }
```

This is the exact AABB of the transformed OBB (conservative for rotation, non-uniform scale and
translation). `Gltf.boundsValid b` is true iff all six components are finite and
`Min.X <= Max.X && Min.Y <= Max.Y && Min.Z <= Max.Z`.

## Acceptance tests

- All six planes reject a box wholly outside that plane, for both perspective and non-square
  viewports.
- Near and far planes use the `[0, 1]` depth convention and honour the camera's `Near`/`Far`.
- A box containing the camera, a box surrounding the view, a box touching a plane, and a box
  whose corners are all outside different planes while crossing the view are all retained.
- A box just outside a plane by less than `frustumTolerance` is retained; beyond it is culled.
- Resizing the viewport / changing FOV / near / far changes membership as expected.
- `transformBounds` matches corner-transform min/max for rotation, non-uniform scale, negative
  scale and offset origins; non-uniform scale in a rotated parent is conservative.
- All functions are pure and allocation-free; repeated calls allocate zero managed bytes.
