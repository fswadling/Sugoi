# Authoring contract — Spec 129

## Manifest format

`project.manifest` moves to **Version 12**. Version 11 and earlier are rejected with the existing
unsupported-version error. The bundled manifest, fixtures and project tests move with it.

### Grass effect on a layered surface

`Grass` is an optional field on `LayeredSurfaceDto`. Imported and project-textured shared ground
are the layered surface's imported-base/project-base cases and texture-blended ground is its
texture-layer case; plain shared shaders are converted to layered surfaces (Spec 128 permits
texture-free layered surfaces).

```text
GrassBindingDto =
    | Constant of Value : float32
    | Painted of Channel : PaintChannel * Zero : float32 * Full : float32

GrassColourModeDto = Surface | Tinted | Custom

GrassDto =
    { Enabled : bool
      Density : GrassBindingDto
      Height : GrassBindingDto
      Width : GrassBindingDto
      Curvature : GrassBindingDto
      Variation : GrassBindingDto
      WindResponse : GrassBindingDto
      MaxSlopeDegrees : float32
      ColourMode : GrassColourModeDto
      Tint : Vec3Dto
      Custom : Vec3Dto }

LayeredSurfaceDto.Grass : GrassDto option
```

Example s-expression fragment:

```text
[Grass
 [Some
  [[Enabled True]
   [Density [Constant 400]]
   [Height [Painted Green 0.1 0.7]]
   [Width [Constant 0.04]]
   [Curvature [Constant 0.25]]
   [Variation [Painted Red 0.1 0.8]]
   [WindResponse [Constant 1]]
   [MaxSlopeDegrees 60]
   [ColourMode Surface]
   [Tint [[X 1] [Y 1] [Z 1]]]
   [Custom [[X 0.25] [Y 0.55] [Z 0.15]]]]]]
```

Rules:

- `Grass None` means the effect was never configured or was removed. Removing grass is an
  undoable shared edit that sets `Grass = None`, releases its channel consumers, preserves stored
  paint/retained roles and, when grass was the only layered content, converts the expression back
  to the equivalent `Imported`/`Texture` surface.
- `[Grass [Some ...]]` with `Enabled False` is a disabled effect whose settings and paint are
  preserved; toggling `Enabled` never deletes the effect. Enabling grass on a plain
  imported/project shared surface atomically creates a layered base with default grass settings
  and **no added channel declarations** (no implicit Red declaration).
- All six numeric settings are required in a `GrassDto`; `MaxSlopeDegrees`, `ColourMode`, `Tint`
  and `Custom` are required. Omitted/unknown fields are raw-symbolic validation errors.
- A grass effect alone counts as layered content: a `LayeredSurface` with `Grass Some` is valid
  even with no texture layers and no channel declarations (imported/project base). Constant
  Roughness/Metallic bindings alone also count as layered content, so removing grass from such a
  surface leaves a valid layered surface. Existing texture-only definitions remain valid with
  `Grass None`.
- The effect is valid on layered PBR and layered cel definitions only.

### Values, units and permissible ranges

| Field | Manifest unit | Range | Validation |
| --- | --- | --- | --- |
| `Density` | blades/m² | 0..400 | finite; zero allowed |
| `Height` | metres | 0.02..2.0 | finite; positive |
| `Width` | metres | 0.005..0.25 | finite; positive |
| `Curvature` | fraction (UI 0–100%) | 0..1 | finite |
| `Variation` | fraction (UI 0–100%) | 0..1 | finite |
| `WindResponse` | fraction (UI 0–100%) | 0..1 | finite |
| `MaxSlopeDegrees` | degrees | 0..90 | finite; default 60 |
| `Tint` components | RGB | 0..1 | finite |
| `Custom` components | RGB | 0..1 | finite |

For a `Painted` binding both `Zero` and `Full` must be finite and in the setting's range.
`Zero` may be greater than `Full` (descending range) and the two may be equal. `Zero` is the
zero-coverage endpoint: an absent paint map or a sample with zero coverage evaluates `Zero`, and
a non-zero `Zero` still applies when there is no map. A `Painted` binding's `Channel` must match
an effective declaration on the same `LayeredSurface` (including a texture layer's implicit
`Blend` declaration); an undeclared/unknown/fifth channel is rejected with the definition and
grass setting name and leaves all existing assignments untouched.

### Zone wind

`StagingDto` gains `Wind : WindDto option`:

```text
WindDto =
    { DirectionDegrees : float32
      SpeedMetresPerSecond : float32
      Strength : float32 }
```

Example:

```text
[Wind
 [Some
  [[DirectionDegrees 90]
   [SpeedMetresPerSecond 4]
   [Strength 0.6]]]]
```

- Absent `Wind` decodes to the default `{ DirectionDegrees = 0; SpeedMetresPerSecond = 1.0;
  Strength = 0.0 }` (still).
- `DirectionDegrees` finite `0..360`; 0° = world +X and the wind direction vector is
  `(cos θ, 0, sin θ)` in world XZ.
- `SpeedMetresPerSecond` finite `0..20`.
- `Strength` finite `0..1` (editor shows 0–100%); `0` stops all grass motion in the zone.
- Decode/encode preserves wind through scenario staging, capture/restore, streaming, playback and
  manifest round-trip.

### Validation and rejection

Validation is shared across manifest load, external reload, editor edits, MCP and preflight:

1. `Surface.validateLayeredSurface` validates declarations/textures (Spec 128) and delegates the
   grass effect to `core/Grass.fs`; errors include the shader definition and setting name.
2. `ShaderLibrary.tryEdit` rejects changing a definition that has `Grass Some` to a non-layered
   surface (for example `Imported`, `Texture` or `WindowFade`) with an actionable diagnostic
   ("remove grass") rather than dropping the effect; disabling alone is not sufficient. The
   explicit Remove operation
   performs the conversion when appropriate; controlled layered edits preserve `Grass`.
5. `Wind.validate` rejects non-finite/out-of-range wind on editor edits and manifest load.
6. Grass consumers participate in existing role-change and Blend-budget validation across live
   and registered uses, texture-role compatibility, and incompatible-assignment checks. Unsafe
   role conversions (for example an Independent grass-consumed channel becoming Blend over the
   Blend budget), missing channels and unsupported surfaces are rejected atomically with the
   affected definition/channel/setting and placement identity.
7. Rejected edits change no definition, assignment, paint, history entry or file; the last valid
   state remains available. Invalid external reloads report the affected definition/zone and
   reason and retain the previous scene, paint and history.

### Paint and channel consumer contract

- Configured grass settings that are `Painted` are channel consumers
  (`GrassSetting of slot * setting * zero * full`) for both PBR and cel layered definitions,
  including when `Enabled = false`. A channel used only by grass is therefore paintable, appears
  with its consumers/endpoints in the Inspector and is included in Blend warnings.
- Multiple settings and textures may share one channel; reading coverage at roots does not modify
  map bytes or roles.
- Grass adds no paint map, texture resource, paint reference field, role or blob format. Existing
  four-channel maps, place mapping, brush/erase/stroke rules, role validation, damaged references,
  Retry Load and Reset Paint are unchanged.
- A target can be painted with grass settings before any map exists; constant settings and painted
  zero endpoints work without a map. Damaged paint is never treated as recovered zero coverage.

### Compatibility

`Grass None` and default wind reproduce existing surfaces/zones. Existing Specs 123–128
definitions, paint, roles and rendering remain valid after the format-12 upgrade; existing
projects without grass keep their appearance. Global grass quality is session/runtime state
(default High) and is not encoded in the manifest or staging.
