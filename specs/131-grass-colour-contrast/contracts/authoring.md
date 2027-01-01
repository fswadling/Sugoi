# Authoring and persistence contract — Configurable grass colour contrast

## Manifest format 13

`project.manifest` uses `Version 13`. Loading accepts format 12 and format 13; every other version
is refused with the existing unsupported-version message. Saving always writes format 13. The
bundled `project.manifest` and test fixtures move to format 13.

### Grass DTOs

```text
GrassShadingDto =
  { RootShadeSparse : float32;  RootShadeDense : float32;  TipLighten : float32
    Transmission : float32;     LeafGain : float32;        PerBladeLean : float32
    CurvatureLean : float32;    ClumpLean : float32;       BandLow : float32
    BandHigh : float32;         BandSoftness : float32;    DiffuseFloor : float32
    SlopeBias : float32 }

GrassContrastDto =
  { ClumpBrightness : float32
    ClumpContrast : float32
    ColourGrouping : float32
    ColourPatchScale : float32
    WarmTint : Vec3Dto
    Shading : GrassShadingDto }

GrassDto =
  { Enabled : bool
    Density/Height/Width/Curvature/Variation/WindResponse : GrassBindingDto
    MaxSlopeDegrees : float32
    ColourMode : GrassColourModeDto
    Tint : Vec3Dto
    Custom : Vec3Dto
    Contrast : GrassContrastDto option }
```

- Encoding always writes `Version 13` and `Contrast` as `Some`, with all fields present.
- **Format 12 file**: `Contrast` is absent; it decodes to `None` and the loader applies
  `Grass.defaultContrast`. No other field changes meaning. The next save writes format 13.
- **Format 13 file**: `Contrast` is required. `None` for a grass definition is refused with a
  message naming the definition; a `GrassContrastDto` or `GrassShadingDto` missing a field fails
  decode through the symbolic-expression error path, whose message names the enclosing fields and
  the definition and setting.
- **Values**: every field must be finite and inside its documented range (see `data-model.md`),
  with the ordering invariants (`RootShadeSparse > RootShadeDense`, `TipLighten > RootShadeSparse`,
  `TipLighten > 1`, `BandLow < BandHigh`, `BandSoftness < (BandHigh - BandLow) / 2`,
  `DiffuseFloor < 1`, `PerBladeLean <= 0.5`). Validation runs through `Grass.validateContrast`
  inside `validateEffect` when the library is built; an invalid value is refused with the definition
  and the setting named and is never clamped, rescaled or defaulted.
- **Non-grass definitions** and every other DTO (zones, staging, paint references, scenarios) are
  unchanged.
- **Duplicate/rename/delete**: duplication copies the composition (so contrast travels with it);
  rename preserves values; deleting a definition in use stays refused as today.
- **Registration**: scenarios capture zone contents referencing the shared definition by name, so a
  registered scene shows the definition's contrast the same way it shows colour mode and tint.

## Editor contract (`editor/SurfaceEditor.fs`, Shaders panel Grass section)

For a grass-capable shared definition, the Grass section shows, after the existing enable/remove
row and binding rows and the colour mode controls, three labelled groups of drag rows drawn with
the existing grass preview/commit helpers:

| Group | Rows |
| --- | --- |
| **Colour contrast** | average brightness (0.5–1.25), contrast (0–0.75), patch scale (0.02–1), shape grouping (0–1) |
| **Shading contrast** | sparse root shade (0.01–1), dense root shade (0.01–1), tip lighten (1–3), transmission (0–2), backlight colour (RGB picker, 0–1), minimum direct light (0–0.95), band low (0.01–0.99), band high (0.01–0.99), band softness (0.001–just below half the band spacing, so dragging to the maximum leaves a valid value) |
| **Lighting shaping** | curvature lean (0–2), clump lean (0–2), leaf gain (0.01–8), per-blade lean (0–0.5), slope bias (0–8) |

- Each row is labelled with its name and range; the backlight colour uses the same colour-picker
  preview/commit pattern as the existing tint and custom colour controls.
- Dragging previews the draft composition on the live scene; release commits one shared-definition
  undo step. Releasing an edit equal to the current value creates no history entry and no project
  write.
- **Reset contrast to defaults** commits `{ effect with Contrast = Grass.defaultContrast }` in one
  undo step; when the contrast already equals the defaults it does nothing (no history entry, no
  write). It leaves grass enablement, bindings, `MaxSlopeDegrees`, colour mode, tint and custom
  colour unchanged.
- A validation failure reports the definition and the setting through the existing diagnostics path
  and leaves the definition, history and project unchanged.
- The controls are drawn whether grass is enabled or disabled; a definition without grass shows no
  contrast group. No other editor panel, MCP tool or paint-consumer list changes.
