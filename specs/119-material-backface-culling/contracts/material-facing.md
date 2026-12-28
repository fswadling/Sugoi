# Contract: Material Facing and Static Draw Selection

This contract fixes the data and renderer interfaces for functional requirements FR-001 through
FR-005 and FR-009. It is internal to Sugoi; the only external authoring surface is the standard
glTF material field described below.

## 1. glTF input contract

`materials[i].doubleSided` is an optional JSON boolean.

| Input | Result |
|---|---|
| property absent | material is single-sided (`DoubleSided = false`) |
| `true` | material is double-sided (`DoubleSided = true`) |
| `false` | material is single-sided (`DoubleSided = false`) |
| any other JSON type (string, number, null, array, object) | the entire asset load fails with a diagnostic naming the glTF path, material index, material name and raw value |

A malformed material fails only the asset that contains it; other assets remain loadable.
An unassigned material (a primitive material index outside the material array) uses the loader's
default material, which is single-sided.

## 2. Runtime material contract

`Texture.Material` carries the resolved `DoubleSided : bool` alongside its PBR factors, texture
bindings and `AlphaMode`. The value is copied from `Gltf.Material` when the asset is built and
travels with `EnvironmentAsset.LoadedSubmesh.Material`; rendering never re-reads the glTF
document. Sidedness is independent of `AlphaMode`:

| Alpha mode | Single-sided allowed | Double-sided allowed |
|---|---|---|
| Opaque | yes | yes |
| Mask / cutout | yes | yes |
| Blend | yes | yes |

## 3. Facing classification contract

For every retained static instance, the world matrix is the same matrix `fillEntity` writes to
the instance buffer:

```text
world = model * orientationMatrix * layerPlacement
```

- `mirrored = not material.DoubleSided && world.GetDeterminant() < 0.0f`
- Double-sided materials are never classified as mirrored for pipeline selection; both sides use
  the no-cull pipeline.
- Mirror cancellation (a mirrored parent and mirrored child) falls out of the product's
  positive determinant.
- A collapsed placement (`determinant == 0`) is classified non-mirrored. Its geometry is
  degenerate and produces no fragments, and its classification never affects other instances.

## 4. Static pipeline contract

| Material | Facing class | Blend? | Pipeline requirement |
|---|---|---|---|
| double-sided | any | no | `CullMode.None`, depth test + write |
| single-sided | normal | no | `CullMode.Back`, depth test + write |
| single-sided | mirrored | no | `CullMode.Front`, depth test + write |
| double-sided | any | yes | `CullMode.None`, depth test, no depth write, source-over blend |
| single-sided | normal | yes | `CullMode.Back`, depth test, no depth write, source-over blend |
| single-sided | mirrored | yes | `CullMode.Front`, depth test, no depth write, source-over blend |

All six variants share the existing static vertex layout, `shaders/static.vert.spv` and
`shaders/static.frag.spv`, depth comparison `LessOrEqual`, 4× MSAA and the static rasterizer's
front-face convention. The material uniform layout is unchanged.

## 5. Batch and draw contract

- The batch registry groups by `(submesh vertex-buffer identity, mirrored)` for single-sided
  materials; a double-sided material uses only the non-mirrored group.
- Each group has its own instance count, start offset and cursor in the existing contiguous
  arrays. Instances of the same submesh and facing class remain instanced in one draw.
- Only groups with a non-zero count emit a draw. A submesh used exclusively in one orientation
  keeps its previous draw-call count; a submesh with both normal and mirrored single-sided
  placements emits separate draws with the matching cull pipeline.
- Empty groups and double-sided materials do not add draws. Draw-call and instance counts reported
  by the batch equal the draws actually submitted.
- Opaque groups are drawn before actors and before blended geometry, as before.
- Transparent items retain their depth-sorted back-to-front order. Their group slot includes the
  facing class; consecutive runs of the same group are drawn with that group's pipeline. A change
  of facing class splits a run but never reorders items relative to the camera.
- Pipeline changes are allowed between groups and runs. The shared `viewProj` uniform may still
  be pushed once per render call because SDL_gpu push uniforms are command-buffer scoped.
- `SubmittedTriangles` continues to count every triangle of every retained submitted instance,
  including single-sided materials. It is not a rejected-face counter.

## 6. Visibility, picking and collision contract

- Layer visibility, proximity streaming, unloading/reloading and camera frustum culling continue
  to decide which instances are retained before grouping; facing selection never revives a culled
  or unloaded instance.
- Selection and physics queries operate on geometry/bounds/physics bodies exactly as before.
  A single-sided surface remains selectable and collidable from both sides; rendering culling must
  not leak into those paths.

## 7. Validation contract

- **Visibility**: a single-sided panel viewed from its authored front shows its material; viewed
  from behind it contributes zero visible samples; the double-sided control remains visible from
  both sides. Opaque, cutout and blended cases obey the same rule.
- **Malformed input**: an asset with an invalid `doubleSided` type reports the asset id and the
  material in its load error; sibling assets remain usable.
- **Savings evidence**: backface rejection is demonstrated by the controlled view above, and
  frame-time deltas are measured against the original double-sided scene under matched views.
  A material flag or audit triangle count alone is not evidence of savings.
