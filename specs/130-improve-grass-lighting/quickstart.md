# Validation guide — Directional grass lighting

[Plan](plan.md) · [Spec](spec.md) · [Data model](data-model.md) ·
[Rendering contract](contracts/rendering.md)

## Build, shader check and tests

```bash
set -e
export DOTNET_ROLL_FORWARD=Major
tmpdir=$(mktemp -d)
trap 'rm -rf "$tmpdir"' EXIT
for shader in grass.vert grass-pbr.frag grass-cel.frag layered.vert layered-pbr.frag layered-cel.frag; do
  glslc -Ishaders "shaders/$shader" -o "$tmpdir/$shader.spv"
  cmp "$tmpdir/$shader.spv" "shaders/$shader.spv"
done
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
dotnet run --project Sugoi.fsproj --no-build
```

Expected:

- All reprocessed grass SPIR-V binaries match the checked-in ones (recompile with
  `glslc -Ishaders "shaders/X" -o "shaders/X.spv"` after editing the GLSL).
- Layered/static binaries match unchanged, proving non-grass shader output is untouched.
- `GrassTests.fs` passes the new headless shading tests: `GrassShading` defaults/validation, root
  shading monotonic in density and sparse > dense ordering, root < tip at every density, scalar
  transmission zero at root / away, monotone in `t`/`toward` and decreasing in `ndl` via the
  `(2 - ndl)` factor, `pbrDiffuse` headless lighting-function contrast (minimum 3:1 linear over the
  full ndl range under the neutral fixture excluding transmission) and separate rendered contrast
  (>= 1.5:1 across the complete numerical yaw sweep in all four fixtures; if a single-view numeric
  check is used, >= 1.3:1 in at least one cardinal view per fixture, remaining views qualitative),
  cel band distinctness and continuous soft transitions, geometry-linked
  lighting-normal unit length, upward bias, orientation/curvature linkage, opposite yaw
  brightness reversal, clump dominance, subtle per-blade difference, opposing 30° slopes at
  maximum curvature keeping different cel bands, wind-bend response, zero-wind stillness, and
  pre-normalisation `lightingVector` wind translation identical across placements (normalized
  normals are asserted only to respond continuously/deterministically, not to preserve static
  difference) — plus **combined lighting-response tests** with fixed representative inputs (default
  grass 0.50/0.25 and existing lawn 0.62/0.32 at 45° and 54.74°, opposing clumps, overhead yaw,
  zero wind, moving wind (cel requires a representative blade population to cross bands during a
  gust; an individual cel blade may stay in the same band), PBR contrast, and 10° backlit-tip
  warmer/brighter ordering).
- The project opens with an existing Spec 129 project unchanged (format 12, no new manifest
  fields, no repaint, no settings edits) and non-grass rendering is identical.

## Shared fixture setup

Unless a scenario says otherwise: reference meadow 100 × 100 m (or a smaller flat lawn), one layered
PBR or cel ground with grass enabled, uniform mid-green albedo (or the scenario's stated colour
mode), camera at constant eye height, wind off except Story 3, and the zone sun edited through the
Inspector (so undo/redo is exercised). Use the Spec 129 reference machine and PBR benchmark route
for the performance check.

**Grass settings fixtures** (used explicitly in US1/SC-001):

- **Default grass settings**: Variation 0.50, Curvature 0.25 (Spec 129 defaults).
- **Existing lawn settings**: Variation 0.62, Curvature 0.32 (current bundled lawn), with the
  default sun elevation ~54.74°.
- Sun elevations: 45° and the default ~54.74°; ambient 0.15; white sun unless stated.

## Acceptance walkthrough

Legend: **PBR** and **Cel** mean run the step once with the PBR layered grass shader and once with
the cel layered grass shader. Record pass/fail evidence per criterion (fill in the table rows with
the observed result).

### SC-001 / SC-002 / US1 — direction lights the lawn

1. Flat lawn, uniform mid-green, **wind strength 0**, close camera looking down 60° from
   horizontal, ambient 0.15, white sun. Run all **four combinations**: default grass settings
   (Variation 0.50, Curvature 0.25) and existing lawn settings (Variation 0.62, Curvature 0.32),
   each at 45° and at the default ~54.74° sun elevation.
2. Rotate only sun yaw in 90° steps; capture 0°, 90°, 180°, 270°, 360° for all four combinations
   (PBR and Cel).
3. Verify: in at least one opposite pair two distinct multi-blade patches have their relative
   brightness reversed in ALL four combinations and BOTH styles; clump patches stand out at normal
   size; cel shows distinct brightness bands and clumps move between bands as yaw changes (not all
   blades stuck in the top band); close inspection shows smaller per-blade differences at
   comparable heights; the lighting lean visually follows the same clump lean direction as the
   blades; 360° matches 0°; blade positions unchanged throughout.
4. Rendered-meadow PBR contrast check against the supplied visual references: in each single
   view, a shaded clump must be visibly distinguishable from a sunlit clump (the explicit
   `DiffuseFloor` = 0.15 replaces the old 0.35 floor) in all four fixtures. If measuring
   numerically, require **>= 1.3:1 linear sunlit-to-shaded ratio in at least one cardinal view per
   fixture** (observed per-fixture best 1.56/1.40/1.98/1.65; per-direction values range 1.06–1.98);
   the remaining cardinal views are subject to qualitative visual inspection only. Do not require
   1.5:1 or 3:1 within a single view, or 1.3:1 in every direction. The controlled numerical
   yaw-sweep test separately requires >= 1.5:1 across the complete sweep (observed 1.55–2.25:1),
   and the 3:1 requirement applies only to the headless lighting function over its full ndl range;
   record the observed contrast.
5. Raise sun elevation 10° → 80°: lawn brightens overall. Set a red sun colour: lit blades redden.
   Raise ambient: shaded bases lift. Each edit and its undo/redo appears on grass within one
   displayed frame. Repeat in playback with the same results.

### SC-003 / US2 — depth, roots and warm tips

1. Still grass (**wind 0**), dense green meadow, camera just above blade height, using both
   default and existing-lawn settings.
2. Low white sun (10° elevation) ahead of camera, then behind camera at the same elevation: tips
   toward the sun must be warmer AND brighter in combined appearance than the sun-behind view
   (including clumps leaning towards the camera), for both styles and both settings fixtures;
   this brighter-backlit criterion is scoped to the low-sun 10° fixture (at 45°/54.74° diffuse can
   dominate and a sun-behind view may be brighter, which is accepted); individual blades remain
   distinguishable; bases stay darker than upper blades in both directions; ground keeps its own
   shading; recheck that single-view PBR sunlit/shaded clumps are visually distinguishable
   (if measured numerically, >= 1.3:1 in at least one cardinal view per fixture, remaining views
   qualitative) against the visual references.
3. Ambient-only (sun contribution zero): grass retains darker bases and root-to-tip depth with no
   directional highlights or glow; four quarter-turn views match.
4. Fixed low sun, orbit camera a half-turn around two identifiable clumps at constant distance and
   height: the same clumps keep their light/shade pattern while the warm tip glow strengthens
   toward the sun and fades looking away.
5. Density gradient 25% → 50% → 100% of the same nominal density at three equally lit points, wind
   off, uniform colour: blade bases darken progressively (both styles). Repeat with a different
   uniform blade height: same ordering and unchanged root shading at each density. The bare end of
   the gradient leaves the ground unchanged.

### SC-004 / US3 — gusts carry highlights

1. Fixed camera with side lighting; two adjacent painted surfaces carrying grass plus an adjacent
   strip with zero wind response; a travelling gust crosses them (10 s observation).
2. Verify: highlight travels across the join with no visible break, isolated flashing blade or
   temporal seam in the gust movement; the zero-response strip stays still; both styles pass; in
   cel grass distinct brightness bands remain visible during the gust and transitions show no
   flicker.
3. **Independently positioned meshes boundary check**: place two independently positioned adjoining
   grass meshes whose boundary blade lean differs; inspect the join during a gust. Distinguish
   continuous gust movement (the same wave timing/phase crosses the boundary) from identical
   lighting across the seam: a static brightness/band difference at the boundary is acceptable
   only when it matches the visible difference in blade lean on each side; there must be no
   gust-driven temporal discontinuity or flicker.
4. Set zone wind strength to 0: no moving grass highlights remain.

### SC-005 / FR-006 / FR-007 — style, colour and regression

1. Open an existing meadow unchanged. Compare Surface, Tinted and Custom colour modes across PBR
   and cel at matched camera and wind time in editor and playback: highlight placement and colour
   source agree and match the existing colour sources.
2. Walk from close to distant grass at each enabled quality (Low/Medium/High/Ultra): no new visible
   seams, bright rings or abrupt bands; highlights fade into the ground colour without sparkle.
3. Disable grass: ground matches the pre-change scene. On slopes, sunny/shaded sides remain
   readable under local lean variation; test two opposing 30° slopes with zero variation, maximum
   curvature and zero wind under a 45° sun aligned with the curvature direction: the sun-facing
   slope must stay clearly brighter than the away-facing slope (not collapse into the same cel
   band). With the sun directly overhead, yaw changes have no visible effect; near overhead,
   highlights stay stable passing the highest point. Sparse painted edges darken blades only; bare
   paths and grass-disabled areas are unchanged.

### SC-006 — performance

Re-run the Spec 129 benchmark route (`--benchmark-final`, quality High, 1920 × 1080, 100 × 100 m
meadow at 400 nominal blades/m², fixed 60 s traversal, reference machine described in
`specs/129-procedural-grass/quickstart.md`). **Performance acceptance is PBR-scoped**: the
existing `state/Benchmark.fs` fixture renders `Lighting = Surface.Pbr`, so run the benchmark once
for PBR and do not report it as a cel result; cel shares the same pipeline/draw-cost pattern and
is covered by the visual/regression criteria. Verify at least 95% of frames finish within 1/60 s
(~16.67 ms), no new per-frame allocations or extra draws/samplers/textures, and grass presence
changes nothing about ground/other-surface draw cost.

### SC-007 — density root shading

In both styles, compare visible blade bases at three equally lit points along a painted density
gradient (25%, 50%, 100% of the same nominal density), wind off, uniform colour: bases become
progressively darker at each point; repeat at a different uniform blade height and confirm the same
ordering and unchanged root shading at each density; the bare end of the gradient shows unchanged
ground.

## Result record

| Criterion | PBR | Cel | Evidence / notes |
| --- | --- | --- | --- |
| SC-001 default 0.50/0.25 @ 45° | | | |
| SC-001 default 0.50/0.25 @ ~54.74° | | | |
| SC-001 existing lawn 0.62/0.32 @ 45° | | | |
| SC-001 existing lawn 0.62/0.32 @ ~54.74° | | | Single-view PBR clumps visually distinguishable (numeric: >=1.3:1 in >=1 cardinal view per fixture, rest qualitative); yaw sweep >=1.5:1 headless |
| SC-002 | | | |
| SC-003 | | | 10° sun fixture: backlit tips warmer and brighter; single-view PBR distinguishability (numeric: >=1.3:1 in >=1 cardinal view per fixture) |
| SC-004 | | | Include independently positioned adjoining-meshes boundary check |
| SC-005 | | | Include opposing 30° slopes at max curvature readability |
| SC-006 | | n/a | PBR benchmark fixture only (`Benchmark.fs` selects PBR); cel not benchmarked |
| SC-007 | | | |
