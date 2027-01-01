# Research — Directional grass lighting

Decisions resolved before design. Each decision names what is chosen, why, and which alternatives
were rejected. Findings are grounded in the existing Spec 129 implementation (`core/Grass.fs`,
`render/Grass.fs`, `shaders/grass.vert`, `shaders/grass-pbr.frag`, `shaders/grass-cel.frag`,
`shaders/common/grass.glsl`) and Specs 123–128 layered material/light code.

## D1. Blade lighting normal

**Decision**: Replace the current flat root-surface normal used for grass lighting with a
per-blade **lighting normal** derived from the **coherent orientation the geometry itself uses**,
built in `shaders/grass.vert` / `common/grass.glsl`:

```text
clump       = grassClump(localPos.xz)                  // existing placement-relative field
clumpYaw    = variation * (0.25 + 0.5 * clump) * 6.2831853  // mean-identity of existing yaw
clumpWidth  = 0.5 + 0.65 * (clump - 0.5)               // mean-identity of existing clumpWidth
clumpTilt   = variation * (clumpWidth - 0.5) * 0.7
sideC       = normalize(cross(restDir, vec3(cos(clumpYaw), 0, sin(clumpYaw)) + vec3(0, 1e-4, 0)))
forwardC    = normalize(cross(sideC, restDir) + restDir * clumpTilt)
horizontal  = vec3(forwardC.x, 0, forwardC.z)
hScale      = length(horizontal)
leanDir     = hScale > 1e-4 ? horizontal / hScale : vec3(0, 0, 1)
leanMag     = curvature * CurvatureLean + variation * (0.55 + 0.35 * clump) * ClumpLean
lean        = leanDir * (leanMag * hScale * LeafGain)
            + vec3(identity2 - 0.5, 0, identity - 0.5) * (PerBladeLean * variation)
            + vec3(windDir.x, 0, windDir.y) * windBendRatio
supportBias = 1 + SlopeBias * length(vec2(worldNormal.x, worldNormal.z))
shadeNormal = normalize(worldNormal * supportBias + lean)
```

Constants: `CurvatureLean = 0.45` (matches the geometry's curve factor), `ClumpLean = 0.45`,
`LeafGain = 1.60`, `PerBladeLean = 0.10`, `SlopeBias = 3.0`. `clumpYaw`/`clumpWidth` substitute
the mean identity 0.5 into the existing geometry formulas, so the dominant lean direction is the
clump-level orientation the geometry actually uses. `curvature * CurvatureLean` is not multiplied
by `variation`, so substantial curvature still produces a visible lean when `variation = 0`. The
`worldNormal * supportBias` term is the artistic bias toward the supporting normal: on level ground
`worldNormal.xz = 0` so `supportBias = 1` (flat-lawn response unchanged), while on slopes the
supporting normal gains weight so opposing slopes stay readable even at maximum curvature.
`windBendRatio = bend / max(bladeHeight, 1e-4)` carries the real gust/strength/response geometry
bend, so highlights travel with wind and stop when bending stops.

Review found that a plain `worldNormal + lean` allowed maximum curvature on two opposing 30° slopes
under a 45° sun to collapse both slopes into the top cel band (ndl 0.987 vs 0.853). With
`SlopeBias = 3.0`, the same fixture gives ndl ~1.0 (top band) for the sun-facing slope and ~0.51
(low band) for the away-facing slope, while both normals remain upward and the flat-lawn response
is unchanged because `worldNormal.xz = 0` there.

**Rationale**: The flat surface normal gives `dot(N, L) = sin(elevation)` on level ground, exactly
why rotating the sun's yaw does nothing today (US1/FR-002). A geometric face normal
(`cross(side, spine)`) is horizontal on upright blades, double-sided-flips, and strobes under
overhead sun. An independent world-space directional field would let a clump visibly lean one way
while its lighting leans another, and was rejected during review. Deriving the lean direction from
the shared clump/rest/curvature orientation keeps shape and lighting connected; using the mean
identity makes clumps dominate while the small `PerBladeLean` identity offset keeps per-blade
differences subtle. With these defaults the lighting normals have sufficient horizontal tilt for
yaw response at 45° and ~54.7° sun elevations without becoming horizontal.

**Alternatives considered**: flat world normal (current; rejected — fails US1); geometric blade
face normal (rejected — flips/dark overhead/harsh); per-blade random normal (rejected —
incoherent, flashes); camera-facing billboard normal (rejected — view-dependent lighting violates
FR-003); independent world-space lean field (rejected — disconnects lighting from actual blade
lean and gives zero static lean at `variation = 0` despite curvature).

## D2. Root shading from local density

**Decision**: Compute the root-to-tip shading factor in the fragment stage from the **evaluated
local density binding** passed from the vertex stage as a normalised varying
(`vDensity = clamp(density / MaxSupportedDensity, 0, 1)`, using the same 400 blades/m² reference
as `selectionThreshold`). `rootShade = mix(RootShadeSparse, RootShadeDense, vDensity)` with
`RootShadeSparse > RootShadeDense` (0.78 → 0.40), blended to `TipLighten` (1.18) by `vBladeT`:
`shadeFactor = mix(rootShade, TipLighten, t)`. This multiplies the ambient + direct light term.

The density is the authored/evaluated binding value (constant or painted channel), read before
distance thinning, LOD height scaling or quality scaling, so height, distance and quality cannot
change root darkening on full-detail blades (FR-008).

**Rationale**: FR-008 and SC-007 require root darkening to increase progressively with local
authored density, including painted density, independent of height/distance/quality, and remain
ordered correctly on a density gradient. Using the already-evaluated binding value is exact,
deterministic and adds no texture or uniform beyond one float varying. Linear mixing in
density is monotone (progressive darkening) and matches the existing `selectionThreshold`
normalisation.

**Alternatives considered**: height-driven root darkening (rejected — FR-008 explicitly forbids
height independence violation); coverage-only or quality-scaled darkening (rejected — quality must
not independently alter strength); baked AO/noise texture (rejected — no new textures/assets per
FR-007 and spec assumptions); exponential curve (unnecessary; linear is monotone and simpler).

## D3. Warm transmission

**Decision**: Warm transmission is a tip-weighted, view-dependent term inside the light sum:
`transmissionFactor = Transmission * toward² * t² * (2 - ndl)`, `toward = clamp(dot(-V, L), 0, 1)`,
added as `lightColor * warmTint * transmissionFactor` with the existing warm tint `(1.0, 0.85, 0.6)`
and `Transmission = 0.55`. The whole light expression (`ambient + lightColor * (diffuseTerm +
warm * transmissionFactor)`) is then scaled by `shadeFactor` and `base`. Because it is multiplied
by `lightColor`, transmission and direct light disappear when the sun contribution is zero; because
`toward` is view-only and diffuse uses the view-independent `shadeNormal`, camera movement changes
only transmission (FR-003).

**Rationale**: Existing backlight applies uniformly along the blade and ignores the root-to-tip
requirement; multiplying by `t²` makes tips glow strongest and roots unaffected. The review's
sample showed that pure `toward²` transmission can leave a backlit blade darker than with the sun
behind, because rotating the sun also changes diffuse illumination (`0.685` vs `0.603` linear green
in the reviewer's existing-lawn example). Physically, transmission is strongest through a backlit
blade, so weighting by `(2 - ndl)` (2 at full backlight, 1 when facing the sun) compensates the
diffuse loss. Review reproduced the low-sun benefit: with existing-lawn settings and a horizontal
viewing direction at 10° sun elevation, combined linear PBR green-channel lighting is 1.207
looking towards the sun vs 0.806 with the sun behind, so backlit tips are clearly warmer and
brighter. At higher sun elevations the diffuse directional term dominates: at 45° it is 0.952 a
towards-sun vs 1.097 sun-behind, and at 54.74° 0.927 vs 1.128. The design therefore claims and
requires the brighter backlit effect only for the low-sun (10°) SC-003 fixture; sun-behind being
brighter at higher elevations is accepted and not a defect.
Keeping ambient outside the `toward` term preserves base shading in ambient-only setups (US2
scenario 3) and retains root-to-tip depth through `shadeFactor`.

**Alternatives considered**: pure `toward² * t²` transmission (rejected — reviewer sample shows
backlit tips can be darker); raising flat `Transmission` alone (rejected — needs an unrealistically
high constant to cover lean-opposed clumps); accepting only a warm tint without brighter tips
(rejected — SC-003 explicitly requires warmer and brighter tips towards the sun); view-dependent
diffuse (rejected — violates landscape-anchored light and FR-003); transmission added outside
light colour (rejected — would glow with a zero sun and in ambient-only).

## D4. PBR and cel diffuse response

**Decision**: Both styles use the same `ndl = clamp(dot(shadeNormal, L), 0, 1)`.
- **PBR grass**: replace the previous `0.35 + 0.65 * ndl` ramp with an explicit floor ramp
  `DiffuseFloor + (1 - DiffuseFloor) * ndl` with `DiffuseFloor = 0.15`. This lowers the fully
  shaded direct-diffuse contribution from 0.35 to 0.15; with ambient 0.15 the combined shaded
  multiplier drops from ~0.50 to ~0.30, giving meaningful shaded-versus-sunlit contrast while
  keeping a soft non-banded response. The headless contrast test checks the lighting function over
  its full ndl range and requires >= 3:1 linear (defaults 1.15/0.30 = 3.83:1). Because the
  upward-biased normals cannot reach ndl 0/1 on the rendered meadow, rendered contrast is measured
  two ways: (a) controlled numerical yaw sweep over 1,001 clump values with mean identities and
  the four sun directions gives ~1.82/1.55/2.25/1.80:1 (default 45°/54.74°, existing lawn
  45°/54.74°) across the complete sweep — require >= 1.5:1 across the sweep in all four fixtures;
  (b) within each cardinal view the observed contrasts range from 1.06 to 1.98:1 (per-fixture
  best 1.56/1.40/1.98/1.65:1 at default 45°/54.74°, existing lawn 45°/54.74°) — require sunlit and
  shaded clumps to be visually distinguishable against the supplied references in every view; if
  measured numerically, require >= 1.3:1 linear in at least one cardinal view per fixture, with
  the remaining cardinal views subject to qualitative visual inspection only. Do not require
  1.5:1 or 3:1 within a single view, or 1.3:1 in every direction.
- **Cel grass**: keep three distinct brightness bands (`0.45`, `0.70`, `1.00`) but move the
  thresholds into the ndl range produced by the coherent normals and soften the edges:
  `BandLow = 0.58`, `BandHigh = 0.78`, `BandSoftness = 0.06`:
  `0.45 + 0.25 * smoothstep(BandLow - w, BandLow + w, ndl) + 0.30 * smoothstep(BandHigh - w, BandHigh + w, ndl)`.

**Rationale**: FR-006 requires distinct bands with softened transitions so moving blades cross
them without abrupt flashes, while PBR stays smooth. The previous cel thresholds (0.20/0.55)
left the highest band full from ndl ≈ 0.61; with the previous weak upward normals the existing
lawn could stay entirely in that band and show no yaw response. Numeric sampling of the new
geometry-coherent normals shows ndl (10th/50th/90th percentiles) of roughly 0.37/0.65/0.92 at 45°
and 0.46/0.72/0.98 at 54.74° for the existing lawn; thresholds 0.58/0.78 therefore place all
three bands and their transitions inside the observed range, so rotating sun yaw moves clumps
between bands for both default and existing-lawn settings. The PBR floor change removes the
washed-out minimum identified in review. Both styles still share normal/density/transmission
inputs so highlight placement agrees (SC-005).

**Alternatives considered**: keeping the 0.35 PBR floor (rejected — washed-out contrast); keeping
cel thresholds 0.20/0.55 (rejected — existing lawn stayed in the top band under high sun); hard
thresholds (rejected — flicker/motion flashing); single cel ramp like layered cel (rejected —
discards Spec 129's three grass bands); PBR wrapped-half-Lambert (alternative; the explicit floor
ramp is simpler and matches the reference contrast check).

## D5. Shading parameters and uniform layout

**Decision**: Add an internal, non-authored `[<Struct>] GrassShading` record in `core/Grass.fs`:
`RootShadeSparse = 0.78`, `RootShadeDense = 0.40`, `TipLighten = 1.18`, `Transmission = 0.55`,
`LeafGain = 1.60`, `PerBladeLean = 0.10`, `CurvatureLean = 0.45`, `ClumpLean = 0.45`,
`BandLow = 0.58`, `BandHigh = 0.78`, `BandSoftness = 0.06`, `DiffuseFloor = 0.15`,
`SlopeBias = 3.0`, plus `defaultShading` and `validateShading` with a module-init fail-fast guard.
Push:
- `GrassFragment` uniform grows to 80 bytes: existing `colourMode`, `tint`, `custom`, then
  `shading = (RootShadeSparse, RootShadeDense, Transmission, TipLighten)` and
  `banding = (BandLow, BandHigh, BandSoftness, DiffuseFloor)`.
- `GrassDraw` vertex uniform grows 384 → 400 bytes: `densityScale` lanes become
  `(1 / candidateDensity, 1 / MaxSupportedDensity, SlopeBias, 0)` and a new `lean` vec4 at offset
  384 carries `(CurvatureLean, ClumpLean, LeafGain, PerBladeLean)`.
- New float varying at location 9 (`vDensity`); location 1 (`vWorldNormal`) is repurposed to carry
  the blade lighting normal (`vShadeNormal`). Geometry `vClump`, `vBladeT`, colour and distance
  varyings are unchanged.
- Pure reference functions include `pbrDiffuse` so the new floor and contrast are headlessly
testable.

**Rationale**: FR-007 forbids new authored settings or settings changes, but the numeric constants
still need a single source of truth and headless testability. F#-held constants mirrored in GLSL
follow Spec 129's precedent (`restDirection`, wind math) and let `GrassTests.fs` verify density
monotonicity, ordering, transmission and banding while the shaders consume the same values through
uniforms. No new uniform block or sampler is introduced.

**Alternatives considered**: hardcode numbers in GLSL (rejected — untestable and can drift from
F# reference); make shading authored fields on `GrassEffect` (rejected — violates FR-007 and
requires format/persistence/DTO/editor changes); add a new uniform block (rejected — unnecessary,
the existing fragment block can carry the values).

## D6. Geometry-linked static orientation, world-space wind continuity

**Decision**: The static lighting lean direction uses the same placement-relative clump field and
yaw/tilt construction the geometry uses (`grassClump(localPos.xz)` with mean identity 0.5), so
lighting follows the blades' coherent orientation and curvature. The wind term remains world-space
(`world.xz` gust and wind direction), matching the existing geometry wind displacement. The
blade geometry and shape variation remain placement-relative and unchanged.

**Rationale**: FR-005 requires moving highlights to follow wind and stay continuous across
adjoining equally exposed patches/surfaces. The world-space gust term guarantees continuous gust
movement (identical timing/phase) across surfaces, but it does **not** make lighting identical
across independently positioned placements: their placement-relative static clump orientations
can differ at the boundary, so the same wind contribution added to different base normals can
produce different brightness (particularly with cel bands). That static difference is expected
and matches the visible blade-lean difference across the boundary; it is not a wind discontinuity.
The design keeps the geometry-linked static orientation because using a separate world-space
static lighting field (an earlier draft) disconnected lighting from actual blade lean and produced
zero static lean at `variation = 0` despite curvature. Acceptance therefore distinguishes
continuous gust movement across a boundary from identical lighting across separately positioned
meshes, and includes an inspection of two independently positioned adjoining meshes during a gust.

**Alternatives considered**: independent world-space lean field (rejected — mismatched with
geometry and zero lean at `variation = 0`); making static lean world-space to force identical
lighting across placements (rejected — disconnects lighting from actual blade lean); per-blade
geometry normal (rejected — identity noise breaks clump dominance); hash per root (rejected — no
clump coherence).

**Alternatives considered**: independent world-space lean field (rejected — mismatched with
geometry and zero lean at `variation = 0`); per-blade geometry normal (rejected — identity noise
breaks clump dominance); hash per root (rejected — no clump coherence).

## D7. Root-to-tip shading profile

**Decision**: Linear blend from the density-driven root shade to the tip lighten value by
`vBladeT`: `shadeFactor = mix(rootShade, TipLighten, clamp(t, 0, 1))`. Ambient, direct and
transmission (via the common light expression) are scaled by it, so ambient-only still shows dark
roots and light tips. Sparse roots (0.78) are lighter than dense roots (0.40) and both remain
darker than the tip (1.18) (FR-008, FR-004).

**Rationale**: Linear is monotone, cheap, matches the existing Spec 129 linear root/tip gradient
(behaviourally familiar) and guarantees "bases darker than tips" whenever `RootShade* < TipLighten`.
No independent height term exists in the formula, satisfying the height-independence requirement.

**Alternatives considered**: smoothstep/exponential profiles (unneeded tuning); height-scaled
gradient (rejected — breaks FR-008 independence).

## D8. Preserving existing colour, fade and ground behaviour

**Decision**: Surface/Tinted/Custom colour selection, clump colour variation, far-distance ground
colour fade, opacity, depth, double-sided pass and all layered material/ground shader output stay
as Spec 129 implements them. Only the grass lighting expression and the inputs feeding it change.

**Rationale**: FR-006 requires colour sources retained; FR-007 requires other surfaces and ground
unchanged; SC-005 compares style/colour combinations and with grass off the ground must match the
pre-change scene. Leaving `common/layered-material.glsl` and all ground shaders untouched
guarantees the latter.

**Alternatives considered**: sharing a new lighting helper with ground shaders (rejected — would
change non-grass output and expand contract scope).

## D9. Frame responsiveness and undo/redo

**Decision**: No caching of lighting inputs is added. Sun direction/colour/ambient, grass
colour/bindings and wind continue to be pushed through the existing per-frame grass uniforms, so
an accepted edit or its undo/redo is visible on grass on the next displayed frame (FR-001).

**Rationale**: Existing Spec 129 already pushes these each frame; the new shading only reads them
in the same push. Nothing new to invalidate.

**Alternatives considered**: precomputing shading factors in F# (rejected — no benefit; shader
already does per-vertex/fragment math; would add CPU work and sync risk).

## D10. Performance approach and benchmark scope

**Decision**: Compute the coherent orientation, lighting normal and normalised density in the
vertex stage once per blade vertex; pass them as varyings; keep fragment math to a few scalar
mixes and a small number of vector ops. Grow the vertex uniform to 400 bytes (adding the `lean`
vec4) and the fragment uniform to 80 bytes; no new textures, samplers, pipelines, draws or CPU
allocations. Re-run the Spec 129 benchmark route (`--benchmark-final` with High) using the
existing PBR benchmark fixture (`state/Benchmark.fs` selects `Lighting = Surface.Pbr`) and scope
SC-006 performance acceptance to PBR; cel shares the same pipeline/draw-cost pattern and is
covered by visual/regression acceptance. Do not run the benchmark twice and claim a cel result.

**Rationale**: The vertex stage already computes clump/hash/wind/curvature and has the geometry
bend; reusing it avoids duplicating trig in the fragment and makes the orientation geometry-linked
at no extra procedural-field cost. Keeping fragment work scalar preserves fill-rate headroom for
the 400 blades/m² reference meadow. The existing benchmark fixture hardcodes PBR; extending it
to select a lighting style is unnecessary for this feature's scope, so performance acceptance is
explicitly PBR-scoped rather than silently reporting PBR twice as both styles.

**Alternatives considered**: computing lighting normal per fragment (rejected — repeats per-vertex
work per fragment and needs wind/bend data not currently passed); compute shader generation
(rejected — Spec 129 already reserved it as a measured fallback; not needed for this change);
adding a benchmark lighting-style switch (deferred — tooling extension, not needed for SC-006
scope).

## D11. Testing and acceptance strategy

**Decision**: 
- Headless F# tests in `test/GrassTests.fs` cover `GrassShading` validation/defaults, root shading
  monotonicity/progressivity in density and sparse-vs-dense ordering, root < tip at each density,
  height independence by construction (no height argument), the scalar transmission factor
  (zero at root/away, monotone in `t`/`toward`), cel bands distinct and soft transitions
  continuous, `pbrDiffuse` floor/contrast, `lightingVector` pre-normalisation wind translation,
  and `lightingNormal` unit length, upward bias,
  slope readability, geometry-orientation linkage, curvature lean at `variation = 0`, clump
  dominance over per-blade weight, subtle per-blade difference, wind-bend response and no change
  when wind is zero.
- Combined lighting-response tests use fixed representative inputs (default grass settings
  Variation 0.50 / Curvature 0.25 and existing lawn settings 0.62 / 0.32; 45° and 54.74° sun
  elevations; ambient 0.15; white sun) to assert PBR brightness variation, cel band changes,
  opposing-clump ordering reversal, overhead-yaw stability, zero-wind stability, wind changing the
  lighting normal for responsive blades and PBR illumination (cel requires a representative
  population of blades to cross brightness bands during a gust — an individual blade may stay in
  the same band), headless lighting-function shaded/sunlit contrast (minimum 3:1 linear ratio
  under the neutral fixture excluding transmission), controlled numerical rendered-contrast yaw
  sweep (>= 1.5:1 across the complete sweep in all four fixtures; if a single-view numeric check is
  used, >= 1.3:1 in at least one cardinal view per fixture, remaining views qualitative), opposing
  30° slopes at maximum curvature keeping measurably different ndl/cel
  bands, and backlit-tip ordering at 10° sun (sun-facing warmer and brighter than sun-behind for
  default and existing-lawn settings, both styles). Per-helper tests alone are not accepted as
  proof of response.
- Boundary continuity: the pure `lightingVector` reference exposes the pre-normalisation sum, so
  headless tests verify the wind contribution is identical in world space across placements with
  differing static clump orientations (the wind-only delta of `lightingVector` is identical; its
  difference between placements equals their static difference before normalisation). After
  normalisation the relationship is nonlinear, so tests assert only that each blade's
  `lightingNormal` responds continuously and deterministically to the shared gust; they do not
  assert that normalized-normal differences equal static differences. Visual SC-004 includes two
  independently positioned adjoining meshes inspected during a gust, distinguishing continuous
  gust movement from static lean/lighting differences.
- Shader check: `glslc -Ishaders` recompiles `grass.vert`, `grass-pbr.frag`, `grass-cel.frag`;
  byte comparison confirms grass binaries updated and layered/static binaries unchanged.
- Visual acceptance: `quickstart.md` fixtures map every user story and SC to a concrete scene and
  expected observation, including yaw response with both default and existing-lawn settings at
  45° and ~54.7° (all four combinations), single-view PBR shaded/sunlit clumps visually
  distinguishable (if measured numerically, >= 1.3:1 in at least one cardinal view per fixture,
  remaining views qualitative; the controlled yaw-sweep test requires >= 1.5:1 across the sweep and
  the headless lighting-function 3:1 is separate),
  backlit-tip warmth/brightness at low sun, cel banding during gusts, independently positioned
  adjoining meshes at a gust boundary, ambient-only, zero sun colour, camera-orbit transmission
  change, density gradient (25/50/100% at two heights) and the PBR-scoped Spec 129 benchmark rerun
  for SC-006.

**Rationale**: GPU shading rules cannot run in xUnit; mirroring the pure numeric rules in F# is
the Spec 129 precedent and catches regressions in thresholds/monotonicity cheaply, while deterministic
fixtures make the visual criteria repeatable.

**Alternatives considered**: SPIR-V source string assertions (rejected — brittle and not
behavioural); golden rendered images (rejected — no existing harness/dependency and would add
assets); leaving everything manual (rejected — loses cheap regression coverage of the numeric
rules).
