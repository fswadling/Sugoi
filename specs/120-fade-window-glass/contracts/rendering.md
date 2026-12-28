# Contract: Static fade rendering and batch integration

**Feature**: `120-fade-window-glass`

## Instance layout (`render/InstanceBuffer.fs`, `render/Gpu.fs`)

- `InstanceBuffer.stride = 160` bytes. One record:

| Bytes | Contents |
|-------|----------|
| 0–63 | model matrix rows (4 × Float4, locations 3–6) |
| 64–111 | normal matrix rows (3 × Float4, locations 7–9) |
| 112–127 | location 10: `(Min.X, Min.Y, Min.Z, Enabled ? 1 : 0)` |
| 128–143 | location 11: `(Max.X, Max.Y, Max.Z, 0)` |
| 144–159 | location 12: `(Inside.X, Inside.Y, Inside.Z, 0)` |

- Static pipeline instance buffer description `Pitch = 160`; attributes 10–12 are Float4 with
  `BufferSlot = 1`. Total attributes = 13 (3 vertex + 10 instance), within SDL_gpu's limit.
- `Min`/`Max` are the pane part's local bounds (`EnvironmentRender.Bounds`); `Inside` is the
  `SelectedPane.Inside`. All are instance-local coordinates.
- `writeInstance` always writes all 13 attributes; disabled instances write zeros with `Enabled = 0`.

## Vertex uniform (`render/Gpu.fs`, `shaders/static.vert`, `world/EnvironmentBatch.fs`)

```glsl
layout(set = 1, binding = 0) uniform PerDraw {
    mat4 viewProj;
    vec4 cameraPos;
} perDraw;
```

- `EnvironmentBatch.ViewProjBytes` is 80 bytes: matrix at 0, `(cameraPos.x, cameraPos.y,
  cameraPos.z, 0)` at 64. Both `EnvironmentBatch.render` and `EnvironmentBatch.renderTransparent`
  push 80 bytes to vertex uniform slot 0 for each static block.
- The fragment `MaterialUniform` (128 bytes, including `uCameraPos` for lighting) is unchanged.

## Vertex shader fade

Inputs: existing vertex attributes, existing model/normal rows, new locations 10–12, and
`perDraw.cameraPos`. Output: existing varyings plus `layout(location = 3) out float vFade`.

```text
fade = 0
if (aFadeMin.w > 0.5):
    localCenter = 0.5 * (aFadeMin.xyz + aFadeMax.xyz)
    localHalf   = 0.5 * (aFadeMax.xyz - aFadeMin.xyz)
    centerW = (model * vec4(localCenter, 1.0)).xyz
    axisX = (model * vec4(localHalf.x, 0, 0)).xyz
    axisY = (model * vec4(0, localHalf.y, 0)).xyz
    axisZ = (model * vec4(0, 0, localHalf.z)).xyz
    insideW = normalize(normalMatrix * aFadeDir.xyz)
    if dot(cameraPos - centerW, insideW) < 0.0:
        // outside: shortest distance to the oriented bounds box
        d = cameraPos - centerW
        closest = centerW
        for each axis (a = axisX/Y/Z):
            if length(a) > eps:
                u = a / length(a)
                closest += u * clamp(dot(d, u), -length(a), length(a))
        dist = length(cameraPos - closest)
        t = clamp((dist - 6.0) / (7.0 - 6.0), 0.0, 1.0)
        fade = t * t * (3.0 - 2.0 * t)
vFade = fade
```

- Constants are fixed at 6.0 m and 7.0 m. Inside (`dot >= 0`, including the plane) gives `fade = 0`.
- Axes are orthogonal under TRS rotation/scale with uniform layer scale (validated layer placement),
  so clamping along each axis gives the shortest distance to the oriented box.
- Fade is per instance, therefore uniform across the whole pane and all its glass submeshes. No
  temporal state; the current camera uniform determines the value each frame.

## Fragment shader (`shaders/static.frag`)

```glsl
layout(location = 3) in float vFade;
...
float alpha = sampled.a * mat.uBaseColor.a;
...
float fadedAlpha = mix(alpha, 1.0, clamp(vFade, 0.0, 1.0));
...
outColor = vec4(color, alphaMode > 1.5 ? fadedAlpha : 1.0);
```

- `AlphaMode = Mask` cutoff still uses `alpha`; opaque output stays `1.0`.
- For selected glass submeshes (`AlphaMode.Blend`), opacity rises from the authored near effective
  alpha to `1.0`; at `vFade = 1` the view behind is fully covered while the PBR tint/texture colour
  is retained (albedo texture alpha no longer opens the view).
- Opaque/mask/unselected instances have `vFade = 0`, so `fadedAlpha = alpha` and output is identical
  to before. Lighting, MSAA, blend state, depth test and pipelines are unchanged.

## Batch (`world/EnvironmentBatch.fs`)

```fsharp
[<Struct>]
type PaneFadeParams =
    { Enabled : bool
      Min : Vector3
      Max : Vector3
      Inside : Vector3 }
```

- `TransparentInstance` gains `Fade : PaneFadeParams`; sorting still uses `Slot`/`Center`.
- `fillRetained`/`fillEntity` accept the layer's `SelectedPane array` (props pass `[||]`). For each
  part, match `(Name, SubmeshIndex, SubmeshCount)`; for each submesh compute:
  - enabled = matched && `sub.Material.AlphaMode = Gltf.Blend` && bounds valid;
  - params = `{ Enabled; Min = r.Bounds.Min; Max = r.Bounds.Max; Inside = matched.Inside }`.
- Opaque-path instances always receive disabled params; blend instances store params on
  `TransparentInstance` and `writeTransparentStaging` writes them when reordering/rewriting.
- `writeInstance` writes the three extra Float4s after the normal matrix rows.
- `EnvironmentLayer.paneFadeFactor` (pure CPU reference) implements the same math for headless
  tests: `fadeFactor cameraWorld paneWorld normalMatrix bounds inside` and
  `effectiveOpacity nearAlpha fade = nearAlpha + (1 - nearAlpha) * fade`.

## Performance and update invariants

- Fixed camera + unchanged scene: `gather` returns false; no rebuild or upload.
- Camera motion: fade is evaluated only in the shader from the camera uniform; no fade-driven
  instance staging writes, buffer uploads or managed allocations. Existing spec 116 transparent
  back-to-front reordering/re-staging remains unchanged.
- Content or pane-selection change: `Zone.setLayerSettings` marks the batch dirty; the next gather
  rewrites instance params; only `InstanceBuffer` staging and the existing upload path are used.
- Selection matching runs only on the dirty fill path; no per-frame selection scan, dictionary or
  closure allocation.
- Shaders: rebuild `shaders/static.vert.spv` and `shaders/static.frag.spv` with `glslc`; the
  existing `CopyShaders` target copies them unchanged.
