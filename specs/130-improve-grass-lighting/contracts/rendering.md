# Rendering contract — Directional grass lighting

This contract governs the grass shader lighting change. The Spec 129 contracts
(`specs/129-procedural-grass/contracts/{authoring,rendering,editing}.md`) remain normative for
everything else: authoring DTOs/format, paint consumers, editing controls, residency, budgets,
culling and draw order are unchanged by Spec 130.

## Resource and binding contract (unchanged)

- Same pipelines: `GrassPbr` (11 fragment samplers) and `GrassCel` (7 fragment samplers), opaque,
  double-sided, depth test/write, instanced blade template with per-root vertex buffer, vertex
  triangle-descriptor storage buffer and vertex paint sampler.
- Same layered material uniform (`set = 3, binding = 0`, `common/layered-material.glsl`) supplying
  `uLightDir`, `uLightColor`, `uAmbient`, `uCameraPos`; no ground shader or shared layered helper
  is modified.
- No new texture, sampler, storage buffer, pipeline or draw pass.

## Uniform contract

### `GrassFragment` (fragment uniform slot 1, binding 1) — 80 bytes

| Offset (bytes) | `vec4` | Meaning |
| --- | --- | --- |
| 0 | `colourMode` | `x` colour mode (0 surface, 1 tinted, 2 custom); unchanged |
| 16 | `tint` | unchanged |
| 32 | `custom` | unchanged |
| 48 | `shading` | `x` RootShadeSparse, `y` RootShadeDense, `z` Transmission, `w` TipLighten |
| 64 | `banding` | `x` BandLow, `y` BandHigh, `z` BandSoftness, `w` DiffuseFloor |

Source of values: `Grass.defaultShading` in `core/Grass.fs`, packed by
`GrassRender.pushUniforms` in `render/Grass.fs`. The fragment push length is 80 bytes.

### `GrassDraw` (vertex uniform slot 0) — grows 384 → 400 bytes

`densityScale` at offset 368: `x = 1 / candidateDensity` (unchanged selection use),
`y = 1 / MaxSupportedDensity` (= 1/400, normalises local density), `z = SlopeBias`, `w = 0`.

New `lean` at offset 384: `x = CurvatureLean`, `y = ClumpLean`, `z = LeafGain`,
`w = PerBladeLean`.

All other lanes (`model`, `normalMatrix`, `viewProj`, `cameraPosTime`, bindings, `wind`,
`quality`, `mapFootprint`, `maxExtents`) are unchanged.

## Varying contract

| Location | Name | Role |
| --- | --- | --- |
| 0 | `vWorldPos` | unchanged |
| 1 | `vWorldNormal` → **`vShadeNormal`** | carries the blade lighting normal (unit, world space) instead of the flat root normal |
| 2–4 | UVs/metric | unchanged |
| 5 | `vBladeT` | root 0 → tip 1; unchanged |
| 6 | `vDistanceFactor` | LOD/far fade only; unchanged |
| 7 | `vCoverage` | unchanged |
| 8 | `vClump` | per-blade/clump colour variation; uses the partially decoupled `grassColourClump` fBm field blended with `grassClump` |
| 9 | **`vDensity`** (new) | `clamp(density / MaxSupportedDensity, 0, 1)` from the evaluated density binding |

Unselected/ineligible vertices keep the existing off-screen path and write `vShadeNormal = (0,1,0)`
and `vDensity = 0`.

## Vertex lighting-normal contract (`shaders/grass.vert` + `common/grass.glsl`)

1. Compute the existing geometry first (root/world position, coverage, evaluated bindings, slope
   eligibility, selection, identity/clump values, height/width/curvature/variation/LOD, wind bend).
   **Blade geometry, root placement, selection, wind displacement and LOD must remain
   bit-for-bit equivalent to Spec 129** (FR-001). `grassClump` is the deterministic
   placement-relative value-noise fBm field; colour variation uses the separate
   `grassColourClump` field, while lighting uses `grassClump`.
2. Derive the **coherent clump orientation** from the same data the geometry uses, using the mean
   identity `0.5` in the existing yaw/tilt formulas (so shapes and lighting agree):
   ```text
   clump            = grassClump(localPos.xz)                // placement-relative fBm field (noise-based)
   clumpYaw         = variation * (0.25 + 0.5 * clump) * 6.2831853
   clumpWidth       = 0.5 + 0.65 * (clump - 0.5)
   clumpTilt        = variation * (clumpWidth - 0.5) * 0.7
   sideC            = normalize(cross(restDir, vec3(cos(clumpYaw), 0, sin(clumpYaw)) + vec3(0, 1e-4, 0)))
   forwardC         = normalize(cross(sideC, restDir) + restDir * clumpTilt)
   horizontal       = vec3(forwardC.x, 0, forwardC.z)
   horizontalScale  = length(horizontal)
   leanDir          = horizontalScale > 1e-4 ? horizontal / horizontalScale : vec3(0, 0, 1)
   ```
3. Lean magnitude combines actual geometry curvature (independent of `variation`) and the clump
   lean:
   `leanMagnitude = curvature * CurvatureLean + variation * (0.55 + 0.35 * clump) * ClumpLean`.
4. `lean = leanDir * (leanMagnitude * horizontalScale * LeafGain)`
   `+ vec3(identity2 - 0.5, 0, identity - 0.5) * (PerBladeLean * variation)`
   `+ vec3(windDir.x, 0, windDir.y) * windBendRatio` where `windBendRatio = bend / max(bladeHeight, 1e-4)`
   uses the same world-space gust/strength/response bend that moves the geometry.
5. `supportBias = 1 + SlopeBias * length(worldNormal.xz)`;
   `vShadeNormal = normalize(worldNormal * supportBias + lean)`. On level ground `worldNormal.xz = 0`
   so the flat-lawn yaw response is unchanged; on slopes the supporting normal gains weight.

Required properties:

- **Geometry-linked**: the dominant static lean direction matches the clump-level orientation the
  geometry uses; a clump leaning one way lights consistently with that lean. With `variation = 0`
  and curvature > 0 the blade still leans and lights (the curvature term is not multiplied by
  `variation`).
- **View-independent**: no camera vector enters `vShadeNormal` (FR-003).
- **Clump-dominant, subtle per-blade**: clump term dominates `PerBladeLean` perturbation; blades
  within a clump differ only subtly (FR-002, SC-001).
- **Slope-readable / upward bias**: `worldNormal * supportBias` keeps the normal predominantly
  upward and a slope's sunny and shaded sides readable even at maximum curvature and zero
  variation (opposing 30° slopes under a 45° sun aligned with curvature must not collapse into the
  same cel band); lean cannot push an eligible blade normal below the horizon. On level ground
  the bias is exactly 1, preserving the flat-lawn yaw response.
- **Wind-following and continuous gust movement**: `windBendRatio` changes the normal as the gust
  bends blades (coherent broad travelling gust plus irregular noise-based local movement); zero
  zone wind strength or zero per-root wind response yields zero wind lean and
  no moving highlight (FR-005/SC-004). The wind component is world-space, so the gust's timing,
  phase and movement are continuous across adjoining equally exposed patches/surfaces. This does
  **not** guarantee identical lighting across independently positioned placements: their
  placement-relative static clump orientations (and therefore their static lighting normals) can
  differ at a boundary, and the world-space wind adds the same bend contribution to different
  base normals. Such a static difference matches the visible blade-lean difference on each side;
  it is not a wind discontinuity. Acceptance inspects the boundary of two independently positioned
  adjoining meshes during a gust for continuous gust movement and for static lighting that tracks
  the visible lean change.

## Fragment lighting contract (`grass-pbr.frag`, `grass-cel.frag`)

Inputs per fragment: `base` (existing colour-mode + clump albedo, unchanged), `N =
normalize(vShadeNormal)`, `L = normalize(uLightDir)`, `V = normalize(uCameraPos - vWorldPos)`,
`ndl = clamp(dot(N, L), 0, 1)`, `t = clamp(vBladeT, 0, 1)`, `vDensity`, `shading`, `banding`,
warm tint `(1.0, 0.85, 0.6)`.

- `shadeFactor = mix(mix(RootShadeSparse, RootShadeDense, vDensity), TipLighten, t)`.
- PBR diffuse term: `DiffuseFloor + (1 - DiffuseFloor) * ndl` (default floor 0.15; replaces the
  previous 0.35 minimum so shaded-versus-sunlit contrast is meaningful and validated).
- Cel diffuse term (three distinct bands, softened transitions, `w = BandSoftness`):
  `0.45 + 0.25 * smoothstep(BandLow - w, BandLow + w, ndl) + 0.30 * smoothstep(BandHigh - w, BandHigh + w, ndl)`
  with default thresholds `BandLow = 0.58`, `BandHigh = 0.78`, `BandSoftness = 0.06`.
- `toward = clamp(dot(-V, L), 0, 1)`; `transmission = Transmission * toward * toward * t * t * (2 - ndl)`.
  The `(2 - ndl)` factor weights transmission toward backlit blades (low `ndl`), preventing the
  diffuse loss from making a backlit tip darker than the reverse view at low sun.
- `light = uAmbient + uLightColor * (diffuseTerm + warm * transmission)`.
- `colour = pow(max(base * shadeFactor * light, 0), 1/2.2)`.
- Far fade (`vDistanceFactor < 0.45`) toward the existing ground colour stays exactly as Spec 129.
- Output alpha remains 1.

Required behaviour and invariants (mapped to FR/SC):

| Invariant | Requirement |
| --- | --- |
| Sun rotates on level lawn with varied lean → some clumps brighten, others darken; full turn returns the pattern; blades do not move. Must hold with both default grass settings and the existing lawn settings (Variation 0.62, Curvature 0.32) at 45° and ~54.7° sun elevation | FR-002, US1, SC-001 |
| **Headless lighting-function contrast**: `pbrDiffuse` over its full ndl range under the neutral fixture (ambient 0.15, white sun, excluding transmission and matching root/tip shading) must give at least a **3:1 linear** ratio (defaults 1.15 / 0.30 = 3.83:1). **Rendered meadow contrast, controlled numerical yaw sweep**: over 1,001 clump values, mean identities and the four sun directions, require at least **1.5:1 linear across the complete yaw sweep** in all four fixtures (observed ~1.55–2.25:1). **Single-view visual contrast**: sunlit and shaded clumps must be visually distinguishable in each view, compared with the supplied visual references; if measured numerically, require **>= 1.3:1 linear in at least one cardinal view per fixture** (observed per-fixture best 1.56/1.40/1.98/1.65; per-direction contrasts range 1.06–1.98), with the remaining cardinal views subject to qualitative visual inspection only. Do not require 1.5:1 or 3:1 within a single view, or 1.3:1 in every direction | FR-002, US1, SC-001 |
| Sun direction/colour/ambient edits and undo/redo visible on grass by the next frame; blade shape/placement/coverage/colour unaffected | FR-001, US1-3, SC-002 |
| Direct light and transmission scale with `uLightColor`; zero sun colour removes both, leaving ambient × `shadeFactor` | FR-004, US2-3, SC-003 |
| `uAmbient` alone retains root-to-tip depth (`shadeFactor` still varies with `t`) | FR-004, US2 |
| Only `transmission` contains `V`; camera orbit with fixed sun preserves sunlight/shade on the landscape, changing only warm tip glow | FR-003, US2-4, SC-003 |
| Warm transmission is strongest at tips (`t²`), fades looking away (`toward²`), weights backlit blades (`2 - ndl`) and vanishes at the root; at low sun (10°) looking towards the sun makes the combined tip warmer and brighter than the sun-behind view for default and existing-lawn settings, both styles. At 45°/54.74° the diffuse term may dominate and sun-behind can be brighter; only the 10° fixture is required | FR-003, US2, SC-003 |
| Opposing 30° slopes at maximum curvature, zero variation, zero wind and a 45° sun aligned with curvature keep measurably different ndl/cel bands (away slope lower), with upward normals | FR-002, US1, SC-001 |
| Root shade decreases monotonically with `vDensity`; sparse roots lighter than dense; bases darker than tips at every density; uses density only (no height/distance/quality term) | FR-008, SC-007 |
| Wind-driven highlight movement follows the world-space gust continuously across adjoining patches/surfaces (identical gust timing/phase); independently positioned placements may differ in their static placement-relative lean and lighting at a boundary, matching the visible blade-lean difference; stops at zero wind strength or zero response; no isolated per-blade flashing | FR-005, US3, SC-004 |
| Cel keeps distinct brightness bands with soft transitions (no hard-threshold flicker); PBR stays smooth; both use the same normal/density/transmission inputs | FR-006, SC-001/SC-004/SC-005 |
| Surface/Tinted/Custom colour sources, far fade, ground shader output and all non-grass surfaces unchanged | FR-006, FR-007, SC-005 |
| No authored settings, DTO, manifest format, quality, persistence or editor change; existing projects gain the behaviour automatically | FR-007, SC-005 |
| Performance within Spec 129's SC-006 target, measured with the existing PBR benchmark fixture; cel shares the same pipeline/draw-cost pattern and is covered by visual/regression acceptance | SC-006 |

## Non-goals

No cast shadows, no new shadow system, no character interaction, no grass geometry/placement/
wind-motion changes, no new artistic controls, no new textures or assets, no changes to ground or
other surface shaders, and no persistence/format change. Performance acceptance is scoped to the
existing PBR benchmark fixture; cel is not benchmarked separately.
