# Contract: Static shader alpha and blended pipeline

**Feature**: `116-transparent-materials` | **Date**: 2026-12-27 | **FRs**: FR-002, FR-003, FR-004, FR-005, FR-006, FR-007, FR-013

## 1. Material uniform (unchanged 128-byte layout)

`StaticMesh.drawInstanced` continues to push one 128-byte `MaterialUniform` block per
static draw. `uFactors` carries the new fields in its previously unused components:

| Offset | Field | Components |
|---|---|---|
| 0 | `uBaseColor` | rgb = base colour, a = base-colour alpha |
| 16 | `uFactors` | x = metallic, y = roughness, **z = alphaCutoff**, **w = alpha mode code** |
| 32 | `uEmissive` | rgb = emissive factor |
| 48 | `uFlags` | x = hasAlbedo, y = normal mode, z = hasMetallicRoughness, w = hasEmissive |
| 64 | `uLightDir` | xyz = toward the sun |
| 80 | `uLightColor` | xyz |
| 96 | `uAmbient` | xyz |
| 112 | `uCameraPos` | xyz |

Alpha mode code: `0 = Opaque`, `1 = Mask`, `2 = Blend` (derived from
`Texture.Material.AlphaMode`). Existing bindings, vertex layout, vertex uniform and
uniform sizes are unchanged.

## 2. `shaders/static.frag` contract

Replace the albedo/alpha logic with:

```glsl
vec4 sampled = mat.uFlags.x > 0.5
    ? texture(uAlbedoMap, vUV)
    : vec4(1.0);
float alpha = sampled.a * mat.uBaseColor.a;
float alphaMode = mat.uFactors.w;   // 0 opaque, 1 mask, 2 blend
if (alphaMode > 0.5 && alphaMode < 1.5 && alpha < mat.uFactors.z) discard;
vec3 albedo = sampled.rgb * mat.uBaseColor.rgb;
```

The diffuse/specular/normal/emissive/ambient lighting inputs and the final gamma encode are
unchanged. The final output becomes:

```glsl
outColor = vec4(color, alphaMode > 1.5 ? alpha : 1.0);
```

- Opaque (`0`): texture alpha is ignored, output alpha is 1.0, no discard.
- Mask (`1`): discard when `alpha < cutoff` (cutoff from parsed `alphaCutoff`, default
  0.5); surviving texels write opaque colour and alpha 1.0.
- Blend (`2`): no discard by cutoff; output colour is the same PBR result and alpha is
  `baseA * texA`; the blend pipeline state performs source-over compositing.
- Factor-only materials (`hasAlbedo = 0`) use `vec4(1.0)`, so alpha is the base-colour
  alpha.
- The fragment output alpha is 1.0 for opaque/mask so the multisampled colour target
  does not carry stray transparency from opaque materials.

Rebuild the committed SPIR-V after editing:

```sh
glslc shaders/static.frag -o shaders/static.frag.spv
```

`Sugoi.fsproj`'s `CopyShaders` target is unchanged (same filename).

## 3. Static pipelines (`render/Gpu.fs`)

The existing `createStaticPipeline` and new `createStaticBlendPipeline` share one private
builder (same sources, vertex descriptions, attributes, MSAA, rasterizer front face and
cull mode). Only the differences below vary:

| State | `StaticPipeline` (opaque + mask) | `StaticBlendPipeline` (blend) |
|---|---|---|
| Vertex shader | `shaders/static.vert.spv` | same |
| Fragment shader | `shaders/static.frag.spv` | same |
| Vertex layout | 32-byte position/normal/uv + 112-byte instance record | same |
| Primitive | `TriangleList` | same |
| Rasterizer | Fill, `CullMode.None`, `FrontFace.CounterClockwise` | same |
| Multisample | `SampleCount = SampleCount` (4), sample mask 0 | same |
| Depth test | enabled, `LessOrEqual` | enabled, `LessOrEqual` |
| Depth write | enabled | **disabled** |
| Colour blend | disabled (default) | enabled: colour `SrcAlpha` / `OneMinusSrcAlpha` / `Add`; alpha `SrcAlpha` / `OneMinusSrcAlpha` / `Add` |
| Colour target format | `swapchainFormat` | same |

`Gpu.Gpu` gains `StaticBlendPipeline : Pipeline`; `Gpu.create` builds it from the same
device/format/depth format; `Gpu.destroy` releases it alongside `StaticPipeline`. Keep
existing pipeline creation failure behaviour (null handle surfaces as before).

## 4. Draw order (`screen/GameplayScreen.fs`)

Inside the scene render pass, in order:

1. sky (procedural/panoramic) — unchanged
2. debug grid (`DebugDraw.draw`) — unchanged
3. `EnvironmentBatch.render` with `StaticPipeline` — unchanged; opaque and mask static
   submeshes only (blended slots have count 0 and are skipped)
4. actors (`CelPipeline`/`OutlinePipeline`) — unchanged
5. **`EnvironmentBatch.renderTransparent`** with `StaticBlendPipeline`, after the actor
   loop and before the gizmo lines
6. editor markers/gizmo lines — unchanged
7. `Ui.draw` — unchanged

`renderTransparent` early-returns when `TransparentCount = 0`, otherwise writes the shared
`viewProj` to the vertex uniform (same 64-byte payload as `render`), binds the blend
pipeline, and issues one instanced draw per run of consecutive same-slot sorted
transparent items with the material uniform, samplers and light/camera data supplied by
`StaticMesh.drawInstanced`.

Consequences:

- Opaque geometry and actors write depth first; blended surfaces depth-test against it
  and are hidden by opaque geometry in front, regardless of their sorted order.
- Blended surfaces do not write depth; back-to-front order among them is CPU-sorted.
- Blended surfaces blend over actors and scenery behind them; actors in front occlude
  them via the opaque depth test.
- Editor markers and UI remain on top and are not tinted by glass.
- MSAA resolve and colour-space behaviour match the opaque pipeline (same target and
  shader encode).

## 5. Statistics

`EnvironmentBatch.DrawCalls` = opaque group count + transparent run count.
`EnvironmentBatch.SubmittedTriangles` includes every retained submesh (opaque, mask and
blended). `FrameStats.DrawCalls` and `FrameStats.SubmittedTriangles` in `GameplayScreen`
therefore include transparency without changing `FrameStats` fields or format.
