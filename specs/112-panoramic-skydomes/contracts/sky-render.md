# Contract: Panoramic sky rendering

**Feature**: `112-panoramic-skydomes` | **Date**: 2026-12-26 | **FRs**: FR-004, FR-005, FR-007,
FR-010 | **SC-002, SC-003**

## Pipelines and shaders

- **Procedural**: unchanged spec 092 `shaders/skydome.vert.spv` +
  `shaders/skydome.frag.spv` and `Gpu.SkydomePipeline`.
- **Panoramic**: the same `shaders/skydome.vert.spv` + new `shaders/skydome_pano.frag.spv`
  (source `shaders/skydome_pano.frag`) and a new `Gpu.SkydomePanoramicPipeline`, created and
  destroyed beside `SkydomePipeline`. Both use the same full-sphere geometry, camera-centred
  rotation-only view-projection, depth test/write disabled, culling disabled, and are drawn first
  in the scene pass so all scene geometry overwrites them (behind geometry, no selectable object,
  collider or bounds change; FR-005).
- The new shader is compiled with `glslc` like the others and included in the `.fsproj` shader
  copy target. Shader `loadShader` descriptor counts for the panoramic fragment: 1 uniform
  buffer, 0 storage buffers, 1 sampler.

## Fragment input / uniforms

`skydome_pano.frag` declares:

```glsl
layout(location = 0) in vec3 vLocalPos;      // world-oriented sphere direction, y up
layout(location = 0) out vec4 outColor;

layout(set = 2, binding = 0) uniform sampler2D uPanorama;  // fragment-sampler set (static.frag convention)

layout(set = 3, binding = 0) uniform SkyPanoUniform {     // fragment uniform slot 0
    vec4 uTransform;   // x = rotationRadians, y = brightness, z/w = 0
} sky;
```

The uniform is 16 bytes; the vertex uniform stays the existing 64-byte `mat4 viewProj`.
Sampler: U address `Repeat`, V address `ClampToEdge`, W `ClampToEdge`, min/mag linear, mipmap
linear (created once in `Skydome.create`, released in `Skydome.release`). The draw reuses a
`Skydome`-held one-entry `GPUTextureSamplerBinding array` set to the resident texture handle +
the sky sampler; it does not allocate per frame.

## Mapping (equirectangular)

For the camera-centred direction `d = normalize(vLocalPos)` (world axes, `y` up):

```text
lat = clamp(d.y, -1.0, 1.0)
v   = 0.5 - asin(lat) / PI

lon = atan(d.x, -d.z) - rotationRadians
u   = 0.5 + lon / (2.0 * PI)

color = texture(uPanorama, vec2(u, clamp(v, 0.0, 1.0))).rgb * brightness
outColor = vec4(pow(color, vec3(1.0 / 2.2)), 1.0)
```

The source alpha is ignored (`.rgb`, alpha 1). The sampled texture is an sRGB GPU format
(display interpretation), so the decoded sample is linear; brightness scales linear light before
the gamma encode; at brightness 0 the output is black.

Orientation conventions:

| Property | Mapping |
|---|---|
| Image centre (`u = 0.5`) at rotation 0 | world horizontal forward `-Z` (the default camera's horizontal forward) |
| Image right (`u > 0.5`) | camera right at that orientation (`+X` at the default orientation) |
| Image top (`v = 0`) | world up (`+Y`) |
| Horizon | `v = 0.5` (midpoint) |
| Longitude seam | `u` wraps because the sampler's U address mode is Repeat; opposite edges meet |
| Poles | `v` clamped to `[0, 1]`; top and bottom poles remain distinct; no inverted sky |
| Positive rotation | degrees → radians; subtracted from longitude → landmarks move clockwise viewed from above; a positive 90° sky rotation is cancelled by a 90° rightward camera turn (SC-002) |

The shader contains no gradient, sun, lighting, shadow or reflection term (FR-005; no
additional procedural sun).

## Draw selection

`GameplayScreen.renderScene` draws the active zone's sky (editor and gameplay alike):

| `zone.Skydome.Mode` | `zone.SkyResidency` | Draw |
|---|---|---|
| `Procedural` | any | `Skydome.draw` with `Gpu.SkydomePipeline`, zenith/horizon colours and resolved light (unchanged) |
| `Panoramic` | `Loaded(reference, resident)` and `Some reference = zone.Skydome.Panorama` | `Skydome.drawPanoramic` with `Gpu.SkydomePanoramicPipeline`, `resident`, `Rotation` in radians, `Brightness` |
| `Panoramic` | `Unloaded`, `Failed`, or reference mismatch | Nothing (disabled appearance; FR-009) |
| `Disabled` | any | Nothing |

The scene's clear colour, geometry, lighting, shadows and environment bounds are untouched by
the panoramic path. The active zone alone determines the visible sky; an inactive zone's loaded
resident is kept only as a shared residency reference.

## Per-frame behaviour

- `Skydome.draw` / `drawPanoramic` write only into the existing reused vertex/fragment byte
  arrays and binding structs; no heap allocation in the frame path.
- Rotation and brightness are read from the current `Settings`; changing them never rebuilds,
  recompresses or re-uploads the texture (FR-010, SC-005).
- Editor and play share this exact draw selection and shader (FR-007 agreement).
