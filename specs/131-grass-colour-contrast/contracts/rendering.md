# Rendering contract — Configurable grass colour contrast

## Resource and binding contract (unchanged)

- PBR grass keeps its 11 samplers and cel its 7; the vertex paint sampler, triangle storage buffer
  and layering material block are unchanged. No new pipeline, pass, texture or descriptor.
- `GrassDraw` (vertex uniform slot 0) and `GrassFragment` (fragment uniform slot 1, binding 1)
  remain the only grass uniform blocks, pushed per draw by `render/Grass.fs`.

## Uniform contract

### `GrassDraw` (vertex, slot 0) — grows 400 → 416 bytes

Existing lanes keep their meaning. Two lanes now carry authored values instead of fixed ones, and
one lane is new:

| Byte | Field | Source |
| --- | --- | --- |
| 368 | `densityScale = (1/candidate, 1/400, SlopeBias, 0)` | `effect.Contrast.Shading.SlopeBias` |
| 384 | `lean = (CurvatureLean, ClumpLean, LeafGain, PerBladeLean)` | `effect.Contrast.Shading` |
| 400 | `colourClump = (ClumpBrightness, ClumpContrast, ColourGrouping, ColourPatchScale)` | **new** |

Staging array `vertexStaging` in `render/Grass.fs` grows to 416 bytes; the push size is `416u`.

### `GrassFragment` (fragment, binding 1, slot 1) — grows 80 → 96 bytes

| Byte | Field | Source |
| --- | --- | --- |
| 48 | `shading = (RootShadeSparse, RootShadeDense, Transmission, TipLighten)` | `effect.Contrast.Shading` |
| 64 | `banding = (BandLow, BandHigh, BandSoftness, DiffuseFloor)` | `effect.Contrast.Shading` |
| 80 | `warmTint = (WarmTint.r, WarmTint.g, WarmTint.b, 0)` | **new** |

Staging array `fragmentStaging` grows to 96 bytes; the push size is `96u`. Both `grass-pbr.frag`
and `grass-cel.frag` declare the added `vec4 warmTint`.

## Varying contract (unchanged)

No varying is added, removed or moved. Location 8 `vClump` keeps its meaning and range; the
fragment stages continue to multiply the selected base colour by it.

## Vertex colour-clump contract (`shaders/grass.vert`, `common/grass.glsl`)

```text
grassColourClump(vec2 worldXZ, float scale)   // fBm field 0..1 at the authored patch scale;
                                              // offset (23.7, 11.3) and seed 19.0 stay fixed
grassClump(vec2 worldXZ)                      // shape clump field, fixed frequency 0.21
clump = grassClump(localPos.xz)
colourField = grassColourClump(localPos.xz, draw.colourClump.w)
colourClump = mix(clump, colourField, draw.colourClump.z)
vClump = draw.colourClump.x + draw.colourClump.y * (colourClump - 0.5)
```

Invariants (verified headlessly through the `clumpColour` mirror and visually in the quickstart):

- `ClumpContrast = 0`: `vClump = ClumpBrightness` — every clump at equal light, height and
  density has the same colour; `ColourGrouping` and `ColourPatchScale` have no visible effect.
- The expression is centred on the noise field's midpoint: `ClumpBrightness` is the average
  multiplier and increasing `ClumpContrast` widens the spread symmetrically around it
  (`± ClumpContrast / 2` at the field's extremes), leaving the average unchanged.
- Colour contrast is independent of blade variation: the formula has no `variation` term, so
  uniformly shaped grass (`variation = 0`) still receives the authored colour variation.
- `ClumpBrightness ∈ 0.5..1.25` and `ClumpContrast ∈ 0..0.75` keep the multiplier within
  `0.125..1.625` for every allowed combination (defaults give `0.88..1.12`), so clumps stay
  readable rather than black or white.
- `vClump` multiplies the base colour **after** the colour mode is selected, so surface, tinted
  surface and custom colour all receive the contrast unchanged.

## Fragment contract (`grass-pbr.frag`, `grass-cel.frag`)

```text
warm = grassParams.warmTint.rgb
light = mat.uAmbient.rgb + mat.uLightColor.rgb * (diffuse + warm * transmission) / PI   // PBR
light = mat.uAmbient.rgb + mat.uLightColor.rgb * (diffuse + warm * transmission)        // cel
```

- The PBR sun term is divided by π exactly like the layered PBR ground's `pbrLighting`, so blades
  at nominal shading are as bright as the ground they grow from; the cel grass already shares the
  cel ground's `ambient + lightColor * band` units.

- `diffuse` is `banding.w + (1 - banding.w) * ndl` (PBR) or `grassCelBand(ndl, banding)` (cel),
  unchanged in form, now driven by the authored `banding` values.
- `transmission = shading.z * toward² * t² * (2 - ndl)` — unchanged; `shading.z` at its minimum
  (0) removes the warm glow; `warmTint` at `(0, 0, 0)` removes the tint colour while keeping the
  transmission brightness term.
- Root/tip shading uses `shading.x/y/w` (sparse/dense root, tip lighten) as before, now authored.
- Far fade, gamma, ground albedo blend and colour-mode selection are unchanged.

## Non-goals

No change to blade geometry (shape, curvature, height, width, taper), wind motion, LOD, selection
thresholds, candidate lattices, patch directories, distance blending, colour-space conversion, or
the `GrassShading` lean/normal formulas other than reading authored inputs.
