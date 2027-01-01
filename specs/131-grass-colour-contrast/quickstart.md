# Validation guide — Configurable grass colour contrast

[Plan](plan.md) · [Spec](spec.md) · [Data model](data-model.md) ·
[Rendering contract](contracts/rendering.md) · [Authoring contract](contracts/authoring.md)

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

- The three grass SPIR-V binaries match after recompilation (recompile with
  `glslc -Ishaders "shaders/X" -o "shaders/X.spv"` after editing GLSL); the layered/static binaries
  match unchanged, proving non-grass shader output is untouched.
- `GrassTests.fs` passes the new headless contrast tests: `GrassContrast` defaults equal the
  documented values (1.00, 0.24, 0.6, 0.18, tint (1.00, 0.85, 0.60), and the 13 `GrassShading`
  defaults); `validateContrast` rejects each out-of-range value and each ordering violation; the
  `clumpColour` mirror is centred on the noise midpoint (average = brightness, spread = ±contrast/2),
  uniform at zero contrast, independent of blade variation, monotone in contrast, and meets the
  SC-002 ratios through the 2.2 gamma; contrast values leave candidate lattice, selection and
  bindings unchanged.
- `GrassIntegrationTests.fs` and `ProjectTests.fs` pass: format 13 round-trips edited contrast,
  format 12 loads with defaults, a format 13 definition missing its contrast block is refused
  naming the definition, a contrast record missing one field is refused naming the setting, an
  out-of-range value is refused naming the definition and setting, and version 11 is still refused.
- `ShaderLibraryTests.fs` / `SelectionTests.fs` pass: a shared-definition contrast edit is one undo
  step, an equal-value commit adds no history entry or write, and reset restores all defaults in
  one step.
- The bundled `project.manifest` loads at format 13 with the grass definition's contrast at the
  documented defaults and the scene renders as before.

## Shared fixture setup

Unless a scenario says otherwise: a flat, evenly painted lawn on a layered PBR or cel ground with
grass enabled, uniform mid-green surface colour (or the scenario's stated colour mode), equal
density/height across neighbouring clumps, wind off, an oblique white sun at ~45° or the default
~54.74°, ambient 0.15, and a close camera looking down at the lawn so clumps fill the view. Edit
through the Shaders panel's Grass section so preview, undo and persistence are exercised. Use the
Spec 129 reference machine and PBR benchmark route for the performance check.

**Definitions for paired readings**: create a second grass definition (Duplicate) with default
contrast so two definitions can sit side by side.

## Acceptance walkthrough

Legend: **PBR** and **Cel** mean run the step once with the PBR layered grass shader and once with
the cel one. Record pass/fail evidence per criterion.

### SC-001 — defaults reproduce the pre-change look

1. Open a project saved before this change (format 12 text with a grass definition). It loads; the
   Grass section shows the documented defaults for all contrast and lighting-shaping controls.
2. Capture matched camera, light and wind-time views before and after the change in both styles.
   The images show no visible difference.
3. Open the bundled format 13 `project.manifest`: same scene, contrast block at the defaults.

### SC-002 / US1 — clump colour contrast

1. With two definitions side by side, leave the second at defaults. On the first, set **contrast**
   to its minimum (0). Neighbouring clumps at equal light, height and density now look the same
   colour (within 5% brightness in a measured capture).
2. Raise contrast through intermediate values to its maximum (0.75). The brightness difference between
   neighbouring clumps grows monotonically; at the maximum, the brightest and darkest clumps differ by
   a visible (gamma-corrected) ratio of at least 1.4 at the noise field's extremes. Real neighbouring
   samples sit inside the field's spread (`0.3..0.7`), where the guaranteed visible ratio is smaller
   (about 1.15 at maximum contrast, about 1.04 at the defaults) and still orders monotonically.
3. Change **average brightness**, **patch scale** and **shape grouping** in turn: the first shifts
   all clumps together, the second changes the size of the contrasting patches, the third changes
   how much the patches align with the blade-shape clumps. With contrast at its minimum, patch
   scale and grouping have no visible effect.
4. Repeat steps 1–2 with the definition's colour mode set to Surface, Tinted and Custom: the
   contrast ordering holds in all three.
5. Confirm the second (unedited) definition's surface never changes.
6. Place a surface using the edited definition in a second zone (and an environment part using it):
   both placements show the same edited contrast as the active zone, while a placement using the
   unedited definition keeps its own look.

### SC-003 / US2 — shading contrast and lighting shaping

1. **Sparse and dense root shade**: raise/lower each on dense and sparse strips; the visible bases
   follow in the expected direction while tips stay brighter than bases and the ground is unchanged.
2. **Tip lighten**: raising it brightens the exposed tips relative to the bases.
3. **Transmission**: with a low sun ahead of the camera, set transmission to 0 — the warm glow on
   backlit tips disappears and the rest of the lighting is unchanged. Change **backlight colour** —
   only the glowing tips change colour (e.g. from warm amber to green).
4. **Banded style**: move **band low**, **band high** and **band softness** — the band sizes and
   edge softness change while the three distinct brightness levels remain visible. Under the
   smooth style the **minimum direct light** lifts or deepens the darkest shaded grass without
   affecting the brightest.
5. **Lighting shaping**: under oblique sunlight raise **curvature lean** and **clump lean** — the
   brightness difference between blades leaning towards the sun and those leaning away increases,
   with no blade moving. On a slope, raise **slope bias** — the sunlit slope side brightens relative
   to level ground while level ground is unchanged. Set lean responses to their minimum: blades
   respond only to the supporting normal and wind bend. Raise **leaf gain** and **per-blade lean**
   to see their gradual effects.
6. Disable grass (Enabled off): the controls remain visible and editable and the scene shows no
   grass; re-enable to see the edited contrast.

### SC-004 — history and reset

1. Drag a control and release: exactly one history step; undo restores the previous look, redo
   reapplies it.
2. Commit a value equal to the current one: no history step, no project write.
3. Change several controls, then press **Reset contrast to defaults**: every contrast and
   lighting-shaping control returns to its documented default in one undo step; colour mode, tint,
   custom colour, density/height/width/curvature/variation/wind-response bindings and max slope keep
   their values. Undo restores the experiment. Resetting when already at defaults creates no
   history step.
4. With grass disabled, reset restores the values but leaves grass disabled.

### SC-005 — round-trip, duplicate, registration

1. Edit every contrast and lighting-shaping control, save, close and reopen: all values and the
   appearance are restored.
2. Duplicate the definition: the duplicate carries the same values and edits independently; the
   source is unchanged.
3. Register a scenario capturing a zone using the edited definition; reopen it and confirm the
   scene shows the definition's contrast values (same as colour mode and tint).
4. Rename the definition: values follow. Delete is refused while in use, as today.

### SC-006 — invariance and performance

1. On a visible meadow, note blade count, blade positions, selection and resident patch data; edit
   contrast. Blade positions, count, selection and residency are identical; the new look appears by
   the next displayed frame with no regeneration pause.
2. Run the PBR benchmark fixture (`state/Benchmark.fs`, High, 1920 × 1080, 60 s traversal) and
   confirm the Spec 129 target is retained (≥ 95% of frames within 1/60 s).

### SC-007 — invalid file handling

1. Copy the format 13 manifest and edit one contrast value out of range (e.g. `ClumpContrast 2`),
   or remove the `Contrast` block, or remove one field from it. Reopening the project is refused
   with a message naming the definition and the setting, and the previously accepted scene and its
   history remain usable.
2. Confirm a format 12 file (no `Contrast` field) still opens with defaults, and its next save
   writes format 13.

## Result record

| Criterion | Style | Result | Notes |
| --- | --- | --- | --- |
| SC-001 | PBR / Cel | | |
| SC-002 | PBR / Cel | | |
| SC-003 | PBR / Cel | | |
| SC-004 | — | | |
| SC-005 | — | | |
| SC-006 | PBR | | |
| SC-007 | — | | |
