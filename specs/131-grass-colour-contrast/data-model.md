# Data Model — Configurable grass colour contrast

This feature turns the grass shader's colour contrast constants and the fixed `GrassShading`
runtime record into authored data carried by `GrassEffect`, persisted in `project.manifest` format
13 and edited in the Shaders panel. Grass geometry, placement, selection, wind, painted bindings,
colour mode and zone data are unchanged.

## 1. Authored model

```text
[<Struct>]
GrassContrast =
    { ClumpBrightness  : float32   // average brightness multiplier of a clump
      ClumpContrast    : float32   // brightness difference between neighbouring clumps (0 = uniform)
      ColourGrouping   : float32   // how much colour patches follow the shared shape clump
      ColourPatchScale : float32   // spatial scale (frequency) of the contrasting colour patches
      WarmTint         : Vector3   // colour of the warm backlight transmission glow
      Shading          : GrassShading }  // existing 13-field record, now authored
```

`GrassEffect` gains one field: `Contrast : GrassContrast`. Every other `GrassEffect` field is
unchanged. `GrassShading` keeps its spec 130 fields, names and defaults.

`defaultContrast`:

| Field | Default | Range | Invariant |
| --- | --- | --- | --- |
| `ClumpBrightness` | 1.00 | 0.5..1.25 | finite |
| `ClumpContrast` | 0.24 | 0..0.75 | finite |
| `ColourGrouping` | 0.6 | 0..1 | finite |
| `ColourPatchScale` | 0.18 | 0.02..1.0 | finite |
| `WarmTint` | (1.00, 0.85, 0.60) | 0..1 per component | all components finite |
| `Shading.RootShadeSparse` | 0.78 | 0.01..1.0 | `> RootShadeDense`, `< TipLighten` |
| `Shading.RootShadeDense` | 0.40 | 0.01..1.0 | `< RootShadeSparse` |
| `Shading.TipLighten` | 1.18 | > 1.0, ≤ 3.0 | `> RootShadeSparse` |
| `Shading.Transmission` | 0.55 | 0..2 | finite |
| `Shading.LeafGain` | 1.60 | 0.01..8 | finite |
| `Shading.PerBladeLean` | 0.10 | 0..0.5 | finite |
| `Shading.CurvatureLean` | 0.45 | 0..2 | finite |
| `Shading.ClumpLean` | 0.45 | 0..2 | finite |
| `Shading.BandLow` | 0.58 | 0.01..0.99 | `< BandHigh` |
| `Shading.BandHigh` | 0.78 | 0.01..0.99 | `> BandLow` |
| `Shading.BandSoftness` | 0.06 | > 0, < `(BandHigh - BandLow) / 2` | finite |
| `Shading.DiffuseFloor` | 0.15 | 0..0.95 | finite |
| `Shading.SlopeBias` | 3.00 | 0..8 | finite |

`validateContrast : GrassContrast -> Result<unit, string>` fails with a field-named diagnostic for
any non-finite or out-of-range value or violated ordering invariant, then delegates to the extended
`validateShading`. `validateEffect` calls `validateContrast effect.Contrast`. A module-init
fail-fast guard (`failwith` on `Error`) asserts `validateContrast defaultContrast`; tests assert the
same. Range constants live in `core/Grass.fs` so the editor rows and validator share one source.

### Pure reference mirror

- `clumpColour (contrast: GrassContrast) (colourClump: float32) : float32` =
  `contrast.ClumpBrightness + contrast.ClumpContrast * (colourClump - 0.5)`.
  The expression is centred on the noise field's midpoint, so `ClumpBrightness` is the average
  multiplier and raising `ClumpContrast` widens the spread symmetrically (`± ClumpContrast / 2`) at
  the field's extremes without moving the average; at `ClumpContrast = 0` every clump is identically
  `ClumpBrightness`. The mirror takes no variation input and the shader applies no variation blend:
  colour contrast is independent of blade variation, so uniformly shaped grass can still vary in
  colour. The default extremes at `colourClump ∈ [0, 1]` are `0.88..1.12`; across every allowed
  brightness/contrast pair the multiplier stays within `0.125..1.625`, so clumps neither turn black
  nor blow out to white.

Existing mirrors (`rootShading`, `bladeShading`, `transmission`, `celBand`, `pbrDiffuse`,
`lightingVector`, `lightingNormal`) are unchanged; they now read the authored `GrassShading`.

## 2. Derived per-root value

`shaders/grass.vert` computes, for each selected and eligible root:

```text
colourField = grassColourClump(localPos.xz, draw.colourClump.w)   // 0..1
colourClump = mix(clump, colourField, draw.colourClump.z)          // shape/colour grouping
vClump      = draw.colourClump.x + draw.colourClump.y * (colourClump - 0.5)
```

`vClump` (varying location 8) multiplies the base colour in both fragment stages after the colour
mode is selected, exactly as before. `grassClump` (0.21) and the colour field's offset `(23.7,
11.3)` and seed `19.0` are fixed, not authored.

## 3. Uniform layout changes

### Vertex `GrassDraw` (slot 0) — grows 400 → 416 bytes

| Byte | Content | Status |
| --- | --- | --- |
| 368 | `(1/candidateDensity, 1/400, SlopeBias, 0)` | same lane, value now from `Contrast.Shading.SlopeBias` |
| 384 | `(CurvatureLean, ClumpLean, LeafGain, PerBladeLean)` | same lane, value now from `Contrast.Shading` |
| 400 | `(ClumpBrightness, ClumpContrast, ColourGrouping, ColourPatchScale)` | **new `colourClump` vec4** |

`render/Grass.fs`: `vertexStaging` 400 → 416, push size `400u` → `416u`.

### Fragment `GrassFragment` (binding 1, slot 1) — grows 80 → 96 bytes

| Byte | Content | Status |
| --- | --- | --- |
| 48 | `(RootShadeSparse, RootShadeDense, Transmission, TipLighten)` | same lane, value now from `Contrast.Shading` |
| 64 | `(BandLow, BandHigh, BandSoftness, DiffuseFloor)` | same lane, value now from `Contrast.Shading` |
| 80 | `(WarmTint.r, WarmTint.g, WarmTint.b, 0)` | **new `warmTint` vec4** |

`render/Grass.fs`: `fragmentStaging` 80 → 96, push size `80u` → `96u`.

`render/Grass.fs` replaces `let shading = Grass.defaultShading` with `let contrast =
effect.Contrast` and `let shading = contrast.Shading`; both grass pipelines are unchanged
(PBR 11 samplers, cel 7).

## 4. Persisted model (manifest format 13)

```text
GrassShadingDto =
  { RootShadeSparse : float32; RootShadeDense : float32; TipLighten : float32; Transmission : float32
    LeafGain : float32; PerBladeLean : float32; CurvatureLean : float32; ClumpLean : float32
    BandLow : float32; BandHigh : float32; BandSoftness : float32; DiffuseFloor : float32
    SlopeBias : float32 }

GrassContrastDto =
  { ClumpBrightness : float32; ClumpContrast : float32; ColourGrouping : float32
    ColourPatchScale : float32; WarmTint : Vec3Dto; Shading : GrassShadingDto }

GrassDto = { ... existing fields ...; Contrast : GrassContrastDto option }
```

- `Project.Version` = `projectVersion` = 13. Encoding always writes `Version 13` with `Contrast`
  present.
- Loading accepts **format 12** (`Contrast = None` → `Grass.defaultContrast`) and **format 13**
  (`Contrast` required: `None` is refused naming the definition). Any other version is refused
  with the existing unsupported-version message.
- A `GrassContrastDto` or `GrassShadingDto` missing one of its fields fails decode through the
  symbolic-expression error path, whose message names the enclosing fields and the definition and
  setting.
- Range and ordering validation runs through `validateContrast` (`validateEffect`) when the shader
  library is built from the decoded DTOs; an invalid value is refused with the definition and
  setting named, never clamped, rescaled or defaulted.

## 5. State, edit and reset semantics

The values are plain authored data on a shared definition; there is no new state machine. Edits
follow the existing shared-shader-definition path:

- **Drag/drag release**: while dragging, the draft composition previews on the live scene; release
  commits one `EditShaderDefinition`-style undo step (the existing shared-edit command).
- **Unchanged value**: no history entry and no project write.
- **Reset contrast to defaults**: one commit of `{ effect with Contrast = Grass.defaultContrast }`,
  one undo step; no history entry or write when the contrast already equals the defaults. Grass
  enablement, bindings, `MaxSlopeDegrees`, colour mode, tint and custom colour are untouched.
- **Duplicate definition**: copies the composition, so the contrast values travel with it.
- **Paint stroke**: a commit goes through the shared-definition edit path, which cancels any
  in-progress paint stroke (as every shared-definition edit does); committed coverage is unchanged
  and the edited look appears by the next displayed frame.
- **Registration**: scenarios capture zone contents, which reference the shared definition by name;
  the definition carries the contrast values, so a registered scene restores them the same way it
  restores colour mode and tint (no per-scene copy is made).
- **Undo/redo**: the existing shared-definition undo restores the previous `Contrast` and the next
  frame's uniform push shows it.
