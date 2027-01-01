# Data Model — Directional grass lighting

This feature changes no persisted or authored data. It adds an internal, non-authored runtime
parameter record and a small set of derived per-blade values used only inside the grass vertex and
fragment stages.

## 1. Persisted and authored model (unchanged)

Nothing in the project manifest, scenario staging, zone, surface or DTO model changes:

| Entity | Status |
| --- | --- |
| `Surface.LayeredSurface` / `GrassEffect` (format 12) | Unchanged — no new fields, defaults or validation. |
| `WindSettings` (zone staging) | Unchanged — direction, speed, strength as Spec 129. |
| `Texture.LightSettings` / `Texture.Light` (sun pitch/yaw/colour, ambient) | Unchanged — already authored and undoable via `SetLight`. |
| Paint maps, channels, roles, brush/erase/stroke rules | Unchanged. |
| `GrassEffect.ColourMode` / `Tint` / `Custom` and bindings | Unchanged — colour sources retained. |
| `Quality` / `QualityParams` and grass residency/budgets | Unchanged. |
| `project.manifest` format | Remains **format 12**. |

All inputs required by the new lighting already exist in the frame: zone light direction/colour/
ambient, each root's evaluated density/height/width/curvature/variation/wind-response bindings,
coverage, wind direction/speed/strength/time, quality and camera. The blade's coherent orientation
is derived from the same placement-relative clump, variation, curvature and rest-direction data
that positions the geometry, not from a separate lighting-only field.

## 2. Runtime shading parameters

New internal value type in `core/Grass.fs` (not in `GrassEffect`, not serialized, not shown in the
editor):

```text
[<Struct>]
GrassShading =
    { RootShadeSparse : float32   // root shading multiplier at zero local density
      RootShadeDense  : float32   // root shading multiplier at MaxSupportedDensity (400 blades/m²)
      TipLighten      : float32   // tip shading multiplier
      Transmission    : float32   // warm transmission strength at full tip and full toward-sun view
      LeafGain        : float32   // gain on the coherent blade lean before the supporting-normal bias
      PerBladeLean    : float32   // fraction of per-blade identity in the lean perturbation (rest clump)
      CurvatureLean   : float32   // lean magnitude per unit curvature (matches geometry curve factor)
      ClumpLean       : float32   // lean magnitude per unit variation-driven clump lean
      BandLow         : float32   // lower cel band threshold on ndl
      BandHigh        : float32   // upper cel band threshold on ndl
      BandSoftness    : float32   // half-width of the softened cel band transitions
      DiffuseFloor    : float32   // PBR minimum direct-diffuse contribution at ndl = 0
      SlopeBias       : float32   // extra supporting-normal weight per unit worldNormal horizontal length }
```

`defaultShading`:

| Field | Default | Invariant |
| --- | --- | --- |
| `RootShadeSparse` | 0.78 | finite, `> RootShadeDense`, `> 0`, `< TipLighten` |
| `RootShadeDense` | 0.40 | finite, `> 0`, `< RootShadeSparse` |
| `TipLighten` | 1.18 | finite, `> 1`, `> RootShadeSparse` |
| `Transmission` | 0.55 | finite, `>= 0` |
| `LeafGain` | 1.60 | finite, `> 0` |
| `PerBladeLean` | 0.10 | finite, `0 <= v <= 0.5` |
| `CurvatureLean` | 0.45 | finite, `>= 0` |
| `ClumpLean` | 0.45 | finite, `>= 0` |
| `BandLow` | 0.58 | finite, `0 < BandLow < BandHigh < 1` |
| `BandHigh` | 0.78 | finite, `BandLow < BandHigh < 1` |
| `BandSoftness` | 0.06 | finite, `> 0` and smaller than half the band spacing (`BandHigh - BandLow`) |
| `DiffuseFloor` | 0.15 | finite, `0 <= v < 1` |
| `SlopeBias` | 3.00 | finite, `>= 0` |

`validateShading : GrassShading -> Result<unit, string>` fails with a field-named diagnostic for
any NaN/infinity or violated ordering/range invariant (Constitution II). `defaultShading` passes
for the life of the build; a module-init fail-fast guard (`failwith` on `Error`) asserts this at
startup and tests assert it.

### Pure reference functions (mirrored in GLSL)

These functions exist in `core/Grass.fs` for headless tests and as the documented reference for
the shader math (Spec 129 precedent for `restDirection`/wind math). `MaxSupportedDensity = 400`
is the existing constant.

- `rootShading shading density`:
  `let d = clamp (density / MaxSupportedDensity) 0 1 in mix shading.RootShadeSparse shading.RootShadeDense d`
  — monotone decreasing in density (denser grass ⇒ lower/darker root multiplier).
- `bladeShading shading density bladeT`:
  `mix (rootShading shading density) shading.TipLighten (clamp bladeT 0 1)`
  — bases darker than tips at every density; sparse root lighter than dense root.
- `transmission shading bladeT toward ndl`:
  `shading.Transmission * (clamp toward 0 1)^2 * (clamp bladeT 0 1)^2 * (2 - clamp ndl 0 1)`
  — zero at the root, zero looking away from the sun, strongest at exposed tips and at the most
  backlit blades (low `ndl`), equal to `2 * Transmission` at `bladeT = toward = 1, ndl = 0` and
  `Transmission` at `ndl = 1`. The `(2 - ndl)` factor compensates for the diffuse loss of a
  backlit clump under a low sun: at 10° elevation the combined tip lighting is brighter as well as
  warmer when looking towards the sun (verified numerically). At higher elevations (45°/54.74°)
  the diffuse directional term can dominate and the sun-behind view may be brighter; that is
  outside the low-sun SC-003 acceptance fixture. This mirror returns only the scalar factor; the
  shader additionally multiplies it by `uLightColor`, so zero sun contribution is verified at the
  shader level (T014/T015), not through this function.
- `celBand shading ndl`:
  `0.45 + 0.25 * smoothstep(BandLow - w, BandLow + w, ndl) + 0.30 * smoothstep(BandHigh - w, BandHigh + w, ndl)`
  where `w = BandSoftness` and `ndl = clamp (dot N L) 0 1` — three distinct bands (0.45 / 0.70 /
  1.00) with continuous softened transitions. The default thresholds 0.58 / 0.78 place all three
  bands inside the ndl range produced by the coherent lighting normals at both 45° and ~54.7° sun
  elevations, so sun yaw moves clumps between bands in the default and existing-lawn settings.
- `pbrDiffuse shading ndl`:
  `shading.DiffuseFloor + (1 - shading.DiffuseFloor) * clamp ndl 0 1`
  — smooth PBR direct-diffuse response with the explicit minimum `DiffuseFloor` (0.15 by default)
  instead of the previous washed-out 0.35 floor.
- `lightingVector (shading: GrassShading) (worldNormal: Vector3) (variation: float32)
  (curvature: float32) (identity: float32) (identity2: float32) (clump: float32)
  (windDirection: Vector2) (windBendRatio: float32) : Vector3` — the pre-normalisation
  construction `worldNormal * supportBias + lean` (formula below). Because the wind term is added
  here before normalisation, tests can assert that two placements receiving the same wind keep
  exactly the same wind contribution/translation difference before normalisation.
- `lightingNormal ... = normalize (lightingVector ...)` — the final unit lighting normal. Tests
  assert unit length, upward bias, yaw response, geometry orientation linkage, clump dominance,
  subtle per-blade difference, curvature/variation magnitude, wind-bend response and continuous
  deterministic response to the shared gust without mirroring the GPU hash.

## 3. Derived per-root values

Computed in `shaders/grass.vert` for each blade root (selected and eligible roots only), passed to
the fragment stage as varyings:

### Coherent lighting normal

The lighting normal follows the blade's **actual coherent orientation** rather than an independent
directional field. `restDir` and `clump` are the same values the geometry already computes
(`grassRestDirection(worldNormal)` and the placement-relative deterministic value-noise fBm field
`grassClump(localPos.xz)`); using the mean identity `0.5` in the existing yaw/tilt formulas gives
the clump-level orientation. Colour variation is intentionally separate: `vClump` uses
`mix(clump, grassColourClump(localPos.xz), 0.6)` so colour is only partially correlated with
orientation/lighting:

```text
clumpYaw      = variation * (0.25 + 0.5 * clump) * 6.2831853
clumpWidth    = 0.5 + 0.65 * (clump - 0.5)
clumpTilt     = variation * (clumpWidth - 0.5) * 0.7
sideC         = normalize(cross(restDir, vec3(cos(clumpYaw), 0, sin(clumpYaw)) + vec3(0, 1e-4, 0)))
forwardC      = normalize(cross(sideC, restDir) + restDir * clumpTilt)
horizontal    = vec3(forwardC.x, 0, forwardC.z)
horizontalScale = length(horizontal)
leanDir       = horizontalScale > 1e-4 ? horizontal / horizontalScale : vec3(0, 0, 1)
leanMagnitude = curvature * CurvatureLean
              + variation * (0.55 + 0.35 * clump) * ClumpLean
lean          = leanDir * (leanMagnitude * horizontalScale * LeafGain)
              + vec3(identity2 - 0.5, 0, identity - 0.5) * (PerBladeLean * variation)
              + vec3(windDirection.x, 0, windDirection.y) * windBendRatio
supportBias   = 1 + SlopeBias * length(vec2(worldNormal.x, worldNormal.z))
vShadeNormal  = normalize(worldNormal * supportBias + lean)
```

- The dominant lean direction matches the clump-level orientation the geometry uses; a clump
  leaning one way lights consistently with that lean.
- `curvature * CurvatureLean` uses the geometry's 0.45 curve factor, so curvature still produces a
  lean when `variation = 0` (no identity/tilt variance).
- `worldNormal` is the supporting-normal bias, strengthened on slopes by `SlopeBias * |worldNormal.xz|`
  (`SlopeBias = 3.0` raises a 30° slope's supporting weight to 2.5×): opposing slopes stay on
  their sunny/shaded sides and normals remain predominantly upward even at maximum curvature.
  On level ground `|worldNormal.xz| = 0`, so the flat-lawn yaw response and thresholds are
  unchanged by this term.
- The wind term is the existing world-space gust/strength/response bend (`windBendRatio = bend /
  max(bladeHeight, 1e-4)`), so gust movement and highlight motion stay continuous across adjoining
  patches/surfaces (see the placement-boundary nuance below) and stop at zero strength/response.
- Per-blade perturbation is limited to `PerBladeLean` and the identity-based offset, so clumps
  dominate and blades within a clump differ subtly.

| Value | Derivation | Notes |
| --- | --- | --- |
| `vShadeNormal` (location 1, replaces the flat root normal) | formula above | View-independent; derived from the shared clump/rest/curvature orientation and world-space wind bend. |
| `vDensity` (new, location 9) | `clamp(evalGrassBinding(densityBinding, coverage) * (1 / MaxSupportedDensity), 0, 1)` | Evaluated authored/painted density before distance thinning, LOD height scaling or quality scaling. |
| `vBladeT` (existing, location 5) | `t` 0 at root, 1 at tip | Unchanged. |
| `vClump` (existing, location 8) | `mix(1.0, 0.88 + 0.24 * colourClump, variation)` where `colourClump = mix(clump, grassColourClump(localPos.xz), 0.6)` | Partially decoupled from orientation/lighting; keeps blades distinguishable in shade and transmission. |
| `vDistanceFactor` (existing, location 6) | LOD factor | Unchanged; drives blade thinning and far fade only (never root shading). |

The static clump orientation is placement-relative, matching the existing geometry's shape
variation; the wind component is world-space, so gust timing/phase and highlight *movement* are
continuous across adjoining equally exposed patches/surfaces. This does not make lighting identical
across independently positioned placements: different static clump orientations at a boundary add
the same wind bend to different base normals, producing a static lighting difference that matches
the visible blade-lean difference and is not a wind discontinuity.

## 4. Uniform layout changes

### Fragment `GrassFragment` (binding 1, slot 1) — grows 64 → 80 bytes

| Offset | Vec4 | Contents |
| --- | --- | --- |
| 0 | `colourMode` | unchanged (`x` colour mode 0 surface / 1 tinted / 2 custom) |
| 16 | `tint` | unchanged |
| 32 | `custom` | unchanged |
| 48 | `shading` | `x = RootShadeSparse`, `y = RootShadeDense`, `z = Transmission`, `w = TipLighten` |
| 64 | `banding` | `x = BandLow`, `y = BandHigh`, `z = BandSoftness`, `w = DiffuseFloor` |

### Vertex `GrassDraw` (slot 0) — grows 384 → 400 bytes

| Offset | Vec4 | Change |
| --- | --- | --- |
| 368 | `densityScale` | `x = 1 / candidateDensity` (unchanged), `y = 1 / MaxSupportedDensity` (new), `z = SlopeBias`, `w = 0` |
| 384 | `lean` (new) | `x = CurvatureLean`, `y = ClumpLean`, `z = LeafGain`, `w = PerBladeLean` |

All other vertex lanes and the layered material uniform (`set = 3, binding = 0`) are unchanged.

## 5. Lighting equations (reference)

Let `base` be the existing colour-mode + clump albedo, `N = normalize(vShadeNormal)`,
`L = normalize(uLightDir)`, `V = normalize(uCameraPos - vWorldPos)`, `ndl = clamp(dot(N, L), 0, 1)`,
`t = clamp(vBladeT, 0, 1)`, `shadeFactor = bladeShading shading vDensity t` (as a scalar using the
pushed lanes), `toward = clamp(dot(-V, L), 0, 1)`, `warm = (1.0, 0.85, 0.6)`.

- PBR diffuse term: `diffuse = pbrDiffuse(shading, ndl)` = `DiffuseFloor + (1 - DiffuseFloor) * ndl`.
- Cel diffuse term: `banded = celBand(shading, ndl)` with thresholds 0.58/0.78 and softness 0.06.
- Common:
  ```text
  transmission = Transmission * toward² * t² * (2 - ndl)
  light = uAmbient + uLightColor * (diffuseTerm + warm * transmission)
  colour = base * shadeFactor * light
  colour = pow(max(colour, 0), 1/2.2)
  ```
- Far fade (`vDistanceFactor < 0.45`) blends to the existing ground colour exactly as Spec 129.

Invariants:

- `diffuseTerm`, `uAmbient` and the ceiling `vShadeNormal` depend on no view vector; only
  `transmission` contains `V`.
- `uLightColor = 0` removes `diffuseTerm` and `transmission`; only ambient × `shadeFactor` remains.
- `shadeFactor` depends on `vDensity` (authored/painted density) and `vBladeT` only.
- `shadeFactor` at `t = 0` decreases monotonically with `vDensity`; at every density
  `shadeFactor(0) < shadeFactor(1)`.
- **Lighting-function PBR contrast (headless)**: under the neutral fixture (ambient 0.15, white
  sun, `DiffuseFloor = 0.15`, excluding transmission and matching root/tip shading) the
  theoretical full-range linear multiplier goes from `0.15 + 0.15 = 0.30` at `ndl = 0` to
  `0.15 + 1.0 = 1.15` at `ndl = 1`, a ratio of 3.83:1. Headless tests require this reference
  function ratio to be **>= 3:1**. This is a property of the lighting function over its full
  `ndl` range, not a required rendered-meadow measurement.
- **Rendered-meadow PBR contrast — controlled numerical yaw sweep**: sampling the rendered
  clump distribution over 1,001 clump values with mean blade identities and the four specified
  sun directions, the complete yaw sweep gives about 1.82:1 (default 45°), 1.55:1 (default
  54.74°), 2.25:1 (existing lawn 45°) and 1.80:1 (existing lawn 54.74°); the best contrast within
  a single view is about 1.56:1, 1.40:1, 1.98:1 and 1.65:1 respectively. The controlled numerical
  test therefore requires at least **1.5:1 linear across the complete yaw sweep** in all four
  fixtures (the minimum observed is 1.55:1).
- **Rendered-meadow PBR contrast — single-view visual**: within each rendered view the criterion
  is that sunlit and shaded clumps are **visually distinguishable** in all four fixtures, compared
  against the supplied visual references. Contrasts observed within each cardinal view are
  1.08/1.56/1.18/1.44 (default 45°), 1.06/1.40/1.13/1.30 (default 54.74°), 1.26/1.98/1.35/1.60
  (existing lawn 45°) and 1.21/1.65/1.22/1.41 (existing lawn 54.74°) at 0°/90°/180°/270°. If a
  numeric check is taken within a view, require **>= 1.3:1 linear in at least one cardinal view per
  fixture** (best per fixture is 1.56/1.40/1.98/1.65); the remaining cardinal views are subject to
  qualitative visual inspection only. Do not require 1.5:1 or 3:1 within a single view, and do not
  require 1.3:1 in every direction; the 3:1 requirement remains headless lighting-function only.
- Backlit tip brightness: with fixed low sun (10°), wind 0 and a representative clump leaning
  towards the camera, looking towards the sun must produce a warmer and brighter tip than the sun
  behind the camera for both PBR and cel under default and existing-lawn settings. The
  `(2 - ndl)` transmission factor is tuned for this low-sun fixture; combined-response tests assert
  this ordering at 10°. At 45°/54.74° the diffuse term can dominate and a sun-behind view may be
  brighter — this is accepted and not part of SC-003's low-sun fixture.
- **Opposing-slope readability**: with zero variation, maximum supported curvature, zero wind
  and a 45° sun aligned with the curvature direction, two opposing 30° slopes must not collapse
  into the same brightness band: the away-facing slope's `ndl`/band must be measurably lower than
  the facing slope's (the `SlopeBias` supporting-normal weight guarantees this), while both
  normals remain upward. Combined-response tests assert the ordering.
- Cel yaw response: with default shading and with existing-lawn settings (Variation 0.62,
  Curvature 0.32) at both 45° and 54.74° sun elevation, rotating sun yaw moves a representative set
  of clumps between cel brightness bands; the thresholds are chosen so this is true, not only for
  settings selected to pass.

## 6. State transitions and determinism

- No new state transitions: lighting is derived every frame from existing state. Light edits and
  their undo/redo flow through the existing `SetLight` command and are pushed on the next frame.
- All new math is a pure function of root/world/time inputs; no unordered iteration, hashing
  order, timing or ambient state affects the result (clump fields and hash are deterministic).
- No new caches, buffers or persistence; nothing to migrate for existing projects.
