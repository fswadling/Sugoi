# Implementation Plan: Directional grass lighting

**Branch**: `130-improve-grass-lighting` | **Date**: 2027-01-01 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/130-improve-grass-lighting/spec.md`

## Summary

Refine the Spec 129 grass shading so sunlight visibly shapes a painted field. The grass vertex
stage stops feeding the flat root surface normal into lighting and instead derives a per-blade
**lighting normal** from the coherent orientation the geometry already uses (placement-relative
clump yaw/tilt, curvature and variation), the blade's actual world-space wind bend, and a small
per-blade perturbation, biased toward the supporting surface normal. The fragment stage uses that
view-independent normal for a soft PBR response with an explicit low diffuse floor or a cel
three-band response whose thresholds sit inside the normal's ndl range and whose transitions are
softened; it darkens blade roots according to the evaluated local density (authored or painted),
brightens exposed tips, and adds a warm, tip-weighted transmission glow that is the **only**
view-dependent term. Shading parameters become a fixed, non-authored `GrassShading` record in
`core/Grass.fs`, pushed through the grass uniforms so the CPU reference functions and headless
tests stay the single source of truth. No manifest format, DTO, authored setting, paint, wind,
geometry, quality or ground/other-surface shader changes are made; every existing project gains
the new lighting automatically. Transmission weights backlit blades (`2 - ndl`) so looking towards
a low sun makes tips warmer and brighter; the PBR diffuse floor is 0.15 with a headless 3:1
lighting-function contrast and a separate rendered-meadow >= 1.5:1 achievable-range criterion.
`SlopeBias` strengthens the supporting-normal bias on slopes so opposing slopes stay readable at
maximum curvature. Rendered contrast is measured separately: >= 1.5:1 across the complete yaw
sweep in the controlled numerical test, and visually distinguishable sunlit/shaded clumps within
each view (if measured numerically, >= 1.3:1 in at least one cardinal view per fixture; remaining
views qualitative). Performance acceptance stays PBR-scoped to the
existing benchmark fixture; both styles are accepted visually and by combined headless response
tests.

## Technical Context

**Language/Version**: F# on .NET 10 (`Sugoi.fsproj`, `test/Sugoi.Tests.fsproj`), GLSL 450
compiled to checked-in SPIR-V with `glslc -Ishaders`.

**Primary Dependencies**: Existing SDL3 / SDL_gpu, layered PBR/cel material bindings and grass
pipeline resources only. No new dependencies, textures, samplers, pipelines or draw passes: the
PBR grass fragment keeps its 11 samplers, the cel variant its 7, and both reuse
`common/layered-material.glsl` light/ambient/camera uniforms together with the existing grass
uniform structs: `GrassFragment` grows 64 → 80 bytes and `GrassDraw` grows 384 → 400 bytes (new
`lean` vec4); no new uniform block is added.

**Storage**: None changed. Project manifest stays **format 12**; `GrassEffect`, `WindSettings`,
`LightSettings`, `LayeredSurface`, paint maps/roles and scenario staging DTOs are untouched.
`GrassShading` is an internal runtime constant record, never persisted and never authored in the
editor. All lighting inputs already exist in the frame: zone sun direction/colour/ambient, grass
colour mode/tint/custom and binding evaluation, wind direction/speed/strength/time, and the root
density binding.

**Testing**: `dotnet test test/Sugoi.Tests.fsproj` (xUnit) plus `glslc -Ishaders` compilation and
byte comparison of `shaders/grass.vert.spv`, `grass-pbr.frag.spv`, `grass-cel.frag.spv` and an
unchanged-binary check for the layered/static shaders. Pure reference math added to
`core/Grass.fs` (`GrassShading`, `defaultShading`, `validateShading`, `rootShading`,
`bladeShading`, `transmission`, `celBand`, `pbrDiffuse`, `lightingNormal`) is tested headlessly in
`test/GrassTests.fs`, including combined lighting-response tests over fixed representative
inputs (default grass 0.50/0.25 and existing lawn 0.62/0.32 settings at 45° and 54.74° sun
elevations, opposite clumps, overhead yaw, zero wind, moving wind, headless PBR 3:1 contrast,
rendered yaw-sweep >= 1.5:1 contrast, pre-normalisation `lightingVector` wind translation,
10° backlit-tip warmer/brighter ordering, opposing 30° slopes at maximum curvature).
Shader-only behaviour (clump coherence, gust continuity, band softening, frame-latency of light
edits) is accepted visually with the fixtures in `quickstart.md`, including shaded-versus-sunlit
contrast against the supplied visual references.

**Target Platform**: Linux desktop (primary), SDL3 GPU capable, same reference machine and camera
route recorded in `specs/129-procedural-grass/quickstart.md` (Arch Linux, Intel Core i5-1235U,
NVIDIA GeForce MX550 2 GB driver 620.85.02; Intel Iris Xe/Mesa as fallback).

**Project Type**: Single desktop F# game/editor application with domain-clustered modules
(`core/`, `render/`, `world/`, `state/`, `editor/`, `shaders/`). This feature touches only the
existing grass shader chain, its uniform packing and the pure grass module.

**Performance Goals**: Retain Spec 129's target (SC-006): 60 FPS at 1920 × 1080 on High, at least
95% of frames within 1/60 s during the fixed 60 s traversal of a 100 × 100 m meadow at 400 nominal
blades/m². Performance acceptance is scoped to the existing PBR benchmark fixture
(`state/Benchmark.fs` selects `Lighting = Surface.Pbr`); cel shares the same pipeline/draw-cost
pattern and is covered by visual/regression acceptance rather than a second benchmark run. The
lighting normal is computed once per blade vertex into a varying; the fragment adds only a
handful of multiplies/mixes and one extra float varying. No new CPU work, draws, samplers or
per-frame allocations; light/wind edits reach grass through the existing per-frame uniform push
by the next displayed frame.

**Constraints**: No authored setting, manifest format, DTO, editor control, paint or wind change;
no ground or non-grass shader output change; no shadows, geometry, wind-motion or quality changes;
the lighting normal's dominant lean direction must come from the coherent blade geometry
orientation and curvature (not an independent directional field), with curvature leaning even at
zero variation; shading must be view-independent except warm transmission; direct light and
transmission must follow sun colour and vanish at zero sun contribution; ambient must retain
root-to-tip depth; root shading must depend only on evaluated local density (not height, distance
or quality); wind-driven highlights must follow the existing gust with world-space continuous gust
movement and stop at zero strength or zero wind response (identical lighting across independently
positioned placements is not required; static lean differences are allowed and must match visible
blade lean); PBR stays smooth with an explicit low diffuse floor (`DiffuseFloor = 0.15`), a
headless lighting-function contrast of at least 3:1 linear, and separate rendered-meadow criteria:
at least 1.5:1 linear across the complete yaw sweep in the controlled numerical test and visually
distinguishable sunlit/shaded clumps within each view (if measured numerically, >= 1.3:1 in at
least one cardinal view per fixture, remaining views qualitative; do not require 1.5:1 or 3:1 in a
single view, or 1.3:1 in every direction); cel keeps distinct bands (thresholds inside the normal's ndl
range) with softened edges; transmission weights backlit blades (`2 - ndl`) so low-sun backlit
tips are warmer and brighter (the brighter-backlit guarantee is scoped to the 10° fixture);
`SlopeBias = 3.0` strengthens the supporting-normal weight on slopes so opposing slopes remain
readable at maximum curvature; existing projects gain the change with no repaint or settings edit.

**Scale/Scope**: Same reference meadow scale as Spec 129 (100 × 100 m, 400 blades/m², tens of
placements). Three grass shaders plus one shared GLSL include, one pure F# constants/mirror block
and one test file change. Out of scope: cast shadows, character interaction, new artistic controls,
grass geometry/placement/wind motion changes, paint or persistence changes.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate | Assessment |
| --- | --- | --- |
| I. Minimalism | No speculative abstractions; only what the spec requires. | **Pass** — one internal `GrassShading` record with defaults and small pure reference functions in the existing `core/Grass.fs`; edits to the existing `common/grass.glsl`, `grass.vert`, `grass-pbr.frag`, `grass-cel.frag` and `render/Grass.fs` uniform push. No new module, pipeline, texture, setting or persistence. |
| II. Fail Loudly | Expected failures use `Result`/diagnostics; broken invariants fail fast. | **Pass** — `validateShading` reports invalid parameter relationships/values explicitly and is asserted by tests; shader expectations (unit normals, ordered bands) are guarded by explicit clamps and `validate`-style assumptions rather than silent defaults; no new user input path is introduced. |
| III. Spec-First | Feature implemented only under this spec. | **Pass** — scope is limited to Spec 130's lighting behaviour; shadows, new controls, geometry/wind motion and ground changes are excluded. |
| IV. Data-Oriented Architecture | Records/DUs, structs for hot data, contiguous data. | **Pass** — `[<Struct>] GrassShading` record; shading values travel in existing packed uniform vec4 lanes and one float varying; no new heap objects or per-blade CPU data. |
| V. Minimise GC Pressure | Hot path avoids allocations. | **Pass** — no CPU change to the per-frame draw path; uniform packing reuses the existing staging arrays; shader work is register math in the existing vertex/fragment stages. |
| VI. Flat, Guard-First Style | Follow `AGENTS.md` flat guard-first conventions. | **Pass** — new F# validation and reference functions use early-return guards and failure arms before success; touched F# code follows the flat style without reformatting unrelated code. |

**Post-Phase 1 re-check**: Pass. No constitution violations require Complexity Tracking.

## Project Structure

### Documentation (this feature)

```text
specs/130-improve-grass-lighting/
├── plan.md              # This file (/speckit-plan command output)
├── research.md          # Phase 0 decisions (D1–D11)
├── data-model.md        # Runtime shading parameters, derived inputs, uniforms/varyings
├── quickstart.md        # Build/shader check, fixture setup and SC-001–SC-007 acceptance guide
├── contracts/
│   └── rendering.md     # Shader lighting model, uniform/varying layout and FR invariants
├── checklists/
│   └── requirements.md  # Existing spec-quality checklist
└── tasks.md             # Task list generated by /speckit-tasks (not created by /speckit-plan)
```

### Source Code (repository root)

```text
Sugoi.fsproj             # unchanged compile order and file list (no new modules)
project.manifest         # unchanged (format 12, no new fields)
docs/
├── RENDERING_NOTES.md   # extend the grass section with the Spec 130 lighting model and recheck
└── PROJECT_STRUCTURE.md # unchanged (no new files or compile-order entries)
core/
└── Grass.fs             # add internal [<Struct>] GrassShading record (13 fields), defaultShading,
                         # validateShading (with module-init fail-fast guard), and pure reference
                         # math rootShading/bladeShading/transmission/celBand/pbrDiffuse/
                         # lightingVector + lightingNormal (full geometry-coherent static + wind
                         # terms) near the existing runtime helpers; authored GrassEffect/
                         # WindSettings/Quality unchanged
render/
└── Grass.fs             # extend pushUniforms: fragment GrassFragment block grows to 80 bytes
                         # (shading = root sparse/dense, transmission, tip lighten; banding =
                         # low/high/softness/diffuse floor); vertex staging grows to 400 bytes with
                         # densityScale = (1/candidate, 1/400, SlopeBias, 0) and lean = (curvature
                         # lean, clump lean, leaf gain, per-blade lean)
shaders/
├── common/
│   └── grass.glsl       # add geometry-coherent lighting-normal helper (mean-identity
                         # clump orientation, curvature/clump lean, subtle perturbation, SlopeBias
                         # supporting-normal weighting on slopes),
                         # softened cel band helper and transmission tip helpers; keep existing
                         # wind/binding/clump/blade helpers; no independent directional field
├── grass.vert           # derive vShadeNormal (repurposed location 1) from coherent geometry
                         # orientation + curvature/variation + world wind bend + supporting-normal
                         # bias; pass normalised local density as new vDensity (location 9);
                         # geometry, selection, wind motion and LOD unchanged
├── grass-pbr.frag       # soft directional response with vShadeNormal and DiffuseFloor (headless
                         # 3:1; rendered yaw sweep >=1.5:1 / single-view distinguishable with
                         # numeric >=1.3:1 in >=1 cardinal view per fixture), density-driven
                         # root-to-tip shading, tip-weighted warm
                         # view-dependent transmission weighted by (2 - ndl) for backlit tips,
                         # light-colour scaling and zero-sun behaviour; colour modes and far fade
                         # unchanged
├── grass-cel.frag       # same lighting inputs with three cel bands at thresholds 0.58/0.78
                         # whose transitions are softened (distinct bands retained, no
                         # hard-threshold flicker); colour modes and far fade unchanged
└── grass*.spv           # recompiled grass binaries; layered/static binaries unchanged
test/
└── GrassTests.fs        # headless tests for GrassShading validation/defaults, root shading
                         # monotonicity/ordering by density, root<tip at each density, scalar
                         # transmission, pbrDiffuse floor/contrast, cel band distinctness/softness,
                         # geometry-linked lighting normal, AND combined lighting-response tests
                         # (default + existing-lawn settings, opposing clumps, overhead yaw,
                         # zero-wind stability, moving-wind change, headless 3:1 function contrast,
                         # rendered yaw-sweep >=1.5:1 / single-view >=1.3:1 in >=1 cardinal view
                         # per fixture (rest qualitative),
                         # 10° backlit-tip brightness, pre-normalisation wind translation
                         # continuity, opposing-slope readability at max curvature)
```

**Structure Decision**: The change stays inside the existing Spec 129 grass chain — no new F#
modules, no `.fsproj` compile-order change and no world/state/editor edits. Pure, headlessly
testable shading parameters and reference math live in `core/Grass.fs` (already compiled before
`render/Grass.fs`) so the GPU uniforms are driven from one F# definition; `render/Grass.fs`
remains the only place that packs uniforms and draws patches; the shader chain keeps its existing
resource bindings (PBR 11 / cel 7 samplers, vertex paint sampler and triangle storage buffer), with
the fragment uniform block extended to 80 bytes and the vertex uniform extended to 400 bytes for
the new `lean` vec4. Lighting inputs are existing frame data (zone light, grass bindings, wind,
root data); the static lean direction is derived from the same clump/rest/curvature data the
geometry uses, not from a new lighting field; nothing new is persisted or authored.

## Delivery Order

1. **Pure shading parameters and reference math**: add `GrassShading` (13 fields), `defaultShading`,
   `validateShading` (asserted by a module-init fail-fast guard), `rootShading`, `bladeShading`,
   `transmission`, `celBand`, `pbrDiffuse`, `lightingVector` and the full geometry-coherent
   static+wind `lightingNormal` to `core/Grass.fs`; extend `test/GrassTests.fs` for parameter
   validation, density monotonicity, root/tip ordering, scalar transmission, `pbrDiffuse`
   floor/contrast, cel band distinctness/softness, geometry-linked lighting-normal properties,
   pre-normalisation wind translation, opposing-slope readability at maximum curvature, and
   combined lighting-response tests using default and existing-lawn settings, opposing clumps,
   overhead yaw, zero wind and moving wind (cel asserts population-level band crossing, not that
   every blade's band changes).
2. **Shader lighting normal and uniform plumbing**: extend `shaders/common/grass.glsl` with the
   geometry-coherent lighting-normal helper (mean-identity clump orientation, curvature/clump
   lean, subtle perturbation, `SlopeBias` supporting-normal weighting on slopes); update
   `shaders/grass.vert` to compute and pass the shade normal and normalised density; extend
   `render/Grass.fs` `pushUniforms` for the 400-byte vertex block (`densityScale.z = SlopeBias`,
   new `lean` vec4) and 80-byte fragment block; keep blade geometry, selection, wind motion and
   LOD bit-for-bit equivalent.
3. **PBR and cel fragment lighting**: update `shaders/grass-pbr.frag` and `shaders/grass-cel.frag`
   to consume the new varyings and shading/banding uniforms, implement the `DiffuseFloor` PBR ramp,
   the 0.58/0.78 cel band thresholds (softened in US3) and the `(2 - ndl)` backlit transmission
   weighting; keep Surface/Tinted/Custom colour sources, far fade and ground output unchanged;
   compile all grass binaries with `glslc -Ishaders` and confirm the layered/static binaries are
   unchanged.
4. **Documentation and acceptance**: add the Spec 130 lighting model to `docs/RENDERING_NOTES.md`;
   run the full build/test suite; execute the `quickstart.md` SC-001–SC-007 visual walkthrough in
   editor and playback (yaw response with both default and existing-lawn settings at both
   elevations, single-view PBR sunlit/shaded clumps visibly distinguishable against the supplied
   visual references, opposing-slope readability, 10° backlit tips); rerun the Spec 129 PBR
   benchmark fixture to confirm SC-006 is retained (performance acceptance is PBR-scoped).

## Complexity Tracking

No constitution violations. The feature adds no new module or abstraction: it reuses the existing
grass shader stages, the existing grass uniform blocks (fragment extended to 80 bytes, vertex
extended to 400 bytes with one new `lean` vec4) and the existing pure-math section of
`core/Grass.fs`. Keeping the numeric parameters in F# and mirrored in GLSL follows the Spec 129
precedent for `restDirection`/wind math so the rules stay headlessly testable without adding any
runtime or persistence surface. Geometry-coherent lighting adds no procedural field: it reuses
the clump/rest/curvature data the vertex stage already computes.
