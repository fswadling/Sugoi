# Rendering contract

[Data model](../data-model.md) · [Authoring](authoring.md) · FR-004–007, FR-012, FR-014

## Resolution and batching

Map `Surface.Expression.Texture` with `Pbr` or `Cel` to `StaticTexturePbr` or `StaticTextureCel`.
Both are statically required programs when referenced, including by unused definitions; lighting
selects a fixed program. Resource names, tile sizes, map presence and image revision never create
shader variants.

`Surface.ResolvedEntry` carries the resolved resource name (`""` for non-texture entries) and
`InstanceData.Data0.X = TileMetres`. Extend the static `DrawGroup` and its dictionary lookup key from
`(vertexBuffer, technique, mirrored)` to `(vertexBuffer, technique, mirrored, resourceName)` (empty
resource for existing draws). Use the identical key in group registration, counting, filling and
retained/non-retained paths so two resources never share a binding accidentally. Same resource with
two tile sizes may share a group (tile size travels in instance data).

Only opaque static submeshes may resolve to a texture technique. Actor/skinned geometry, window fades,
cutout/mask and blended submeshes are not eligible; a texture assignment reaching an ineligible
submesh (for example, geometry unavailable at edit time then attached later) resolves to the
engine-owned `StaticDiagnostic` presentation. Invalid geometry uses diagnostic resolution independently
of image availability.

At draw time, for a texture group, look up the resource's current `ProjectTextureBinding` in the
startup texture store by resource name. If available, bind its samplers and push the texture uniform.
If unavailable (missing/unreadable/upload-failed map), draw that group with `StaticDiagnostic` and
the engine diagnostic material; never fall through to the imported model material. Non-texture
groups keep the existing binding path unchanged. An image swap for the same resource name takes effect
on the next displayed frame without re-resolving slices or rewriting instance buffers.

## Mapping

Use `shaders/texture.vert` with the existing static vertex inputs and the 160-byte instance stream.
Bind `Data0` at vertex location 10 (byte offset 112); `Data0.x` is `TileMetres`. Keep the existing
per-draw vertex uniform layout at set 1 binding 0 (`viewProj`, `cameraPos`). Use the final GLSL
object-to-world matrix's columns 0 and 2, which include part, model, orientation and layer scale. Use
the pre-transform mesh position `p`, with no per-submesh bounds offset.

```text
X = model[0].xyz
Z = model[2].xyz
u = normalize(X)
v = normalize(Z - dot(Z, u) * u)
d = p.x * X + p.z * Z
uv = vec2(dot(d, u), dot(d, v)) / TileMetres
```

Tile metre value must be finite and positive (validated at authoring). Guard zero/collinear axes and
degenerate `TileMetres` before normalisation, and fall back to a finite UV using the geometry normal.
Vertical faces may stretch under the local XZ projection. Translation drops out and rotation carries
both basis vectors; non-uniform scale changes repeat counts while preserving physical tile size along
the transformed axes. Mirroring keeps increasing local coordinates with the object. Pass continuous
UVs (no per-tile fract) to the repeating sampler so mip derivatives remain correct. Mesh texture
coordinates are neither required nor used.

## Fragment interface

Use set 2 contiguous sampler bindings and set 3 binding 0 with a 128-byte uniform footprint. Reserve
the first `vec4` for `(normalMode, hasEmissive, hasRoughness, hasMetallic)`, then light/camera fields
in the remaining slots consistent with the shared `TextureMaterialUniform` declaration. Bind valid
placeholder textures (for example the shared white placeholder handle) for absent optional inputs;
presence flags select defaults and prevent unintended sampling. Normal mode follows the engine
convention: `0` no normal map, `1` full RGB tangent-space normal, `2` BC5 compressed normal requiring
Z reconstruction.

| Binding | Role | Value | Omitted |
| --- | --- | --- | --- |
| 0 | Albedo (base colour) | sRGB-decoded RGB sampled directly; alpha ignored; required | Invalid resource |
| 1 | Normal | Linear tangent-space normal (mode 1 full RGB; mode 2 BC5 with Z reconstruction) | Geometry normal |
| 2 | Emissive | sRGB-decoded RGB | Black |
| 3 | Roughness | Linear scalar from red channel, clamped to `0.05..1.0` | 0.8 |
| 4 | Metallic | Linear scalar from red channel | 0 |

- `texture-pbr.frag` declares five samplers (set 2 bindings 0–4) and shares mapping/decode helpers
  from `shaders/common/texture-material.glsl`.
- `texture-cel.frag` declares three samplers (set 2 bindings 0–2) and omits roughness/metallic
  bindings; it still validates all assigned maps for availability. Cel uses base colour, normal and
  emissive, feeding the existing cel band lighting plus linear emission.
- Albedo/emissive GPU textures use the existing sRGB `Display` formats (`Bc7Srgb` / `Rgba8Srgb`), so
  the GPU decodes to linear once; the fragment shader must **not** apply another sRGB conversion.
  Roughness/metallic use the linear `Numeric` format and read `.r`; they are standalone scalars, not
  packed metallic-roughness channels. Roughness must be clamped to `0.05..1.0` (matching
  `static-material.glsl`): an entirely black roughness map otherwise yields zero roughness and can
  divide by zero in `pbr.glsl` when the normal aligns with the halfway vector. Normal uses `Normal`
  (BC5 or RGBA8 linear).
- Add linear emission before the existing output encoding. Write opaque alpha; texture surfaces do
  not perform imported alpha cutout/blending and never enter the transparent queue. No imported
  material factors or tint apply (base colour is used untinted; omitted-map defaults are independent
  of the imported material).
- Normal detail: derive the tangent basis from screen-space derivatives of world position and
  continuous UVs, orthogonalise against the world normal, and use the signed UV determinant so
  mirrored transforms keep correct handedness; guard near-zero derivatives. Reuse the existing
  BC5 blue reconstruction.

## Pipelines and lifetime

Add opaque cull triplets for texture PBR and texture cel (`StaticPipelineSet.TexturePbrOpaque`,
`TextureCelOpaque`) alongside the existing sets. Load `texture.vert`, `texture-pbr.frag` and
`texture-cel.frag` in `Gpu.createStaticPipelines` with the texture instance layout (Data0 at location
10 / offset 112; remaining instance bytes may still be present from the shared 160-byte layout).
Release both triplets in `Gpu.destroy`. Use the existing static-cull selection by material
double-sidedness and mirrored facing class; there are no texture blend or window variants.

Compile and check in all three SPIR-V binaries (`shaders/texture.vert.spv`,
`shaders/texture-pbr.frag.spv`, `shaders/texture-cel.frag.spv`) and copy them in the `CopyShaders`
target. Keep existing imported, diagnostic, window, actor, transparent and sky rendering paths
unchanged. `SurfaceBinding` gains texture material uniform packing, texture sampler binding (5 PBR /
3 cel) and texture pipeline selection; `EnvironmentBatch.render` takes the project texture store (or
a lookup view) so texture groups can resolve their binding and diagnostic fallback without changing
existing group behaviour.

## Registration/render interaction

Texture resource availability is evaluated from the startup source store:

- ready resource (all assigned maps readable and uploaded) → renderer draws the texture technique;
- unavailable resource (missing/unreadable/upload-failed map) → affected surfaces use
  `StaticDiagnostic` and registration rejects the use;
- a successful repair/editor change rebuilds the resource binding, and the next displayed frame
  draws the new state.

Switching zones or layers must not decode image files or upload GPU representations after project
open; only bindings and draw groups change. Project texture GPU representations live in a separate
project table (`ProjectTextureBytes`, not `Loader.Textures`/`ResidentTextureBytes` or the asset
`TextureReport`). `ProjectTextures.release` frees store-owned handles before `Assets.release` frees
project representations and existing asset textures before device destruction.
