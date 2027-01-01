# Implementation Plan: Configurable grass colour contrast

**Branch**: `131-grass-colour-contrast` | **Date**: 2027-01-01 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/131-grass-colour-contrast/spec.md`

## Summary

Lift the grass shader's colour contrast constants out of GLSL literals and the fixed `GrassShading`
record into an authored `GrassContrast` record carried by `GrassEffect`, edited in the Shaders
panel's existing Grass section and persisted in `project.manifest` (format 12 → 13, with format 12
accepted once and loaded with the documented defaults). The authored values cover the four colour
clump fields (brightness 0.88, contrast 0.24, colour-to-shape grouping 0.6, patch scale 0.18), the
warm backlight tint (1.00, 0.85, 0.60), and the thirteen existing `GrassShading` fields (root/tip
shading, transmission, smooth diffuse floor, banded thresholds/softness, and the lean/slope
lighting-shaping values). Only two uniform lanes are new — one vertex `vec4` for the colour clump
fields and one fragment `vec4` for the warm tint — because the shading and shaping values already
travel in `GrassDraw` and `GrassFragment`. `render/Grass.fs` pushes the effect's authored values
instead of `Grass.defaultShading`. The Shaders panel gains drag rows in three labelled groups, a
backlight colour picker and one "Reset contrast to defaults" button, all following the existing
live-preview/one-undo-step grass pattern. No geometry, selection, wind, painted binding, colour
mode or ground behaviour changes; default values reproduce today's look exactly.

## Technical Context

**Language/Version**: F# on .NET 10 (`Sugoi.fsproj`, `test/Sugoi.Tests.fsproj`), GLSL 450 compiled
to checked-in SPIR-V with `glslc -Ishaders`.

**Primary Dependencies**: Existing SDL3 / SDL_gpu and the layered PBR/cel grass pipelines only. No
new dependencies, textures, samplers, pipelines or draw passes: PBR grass keeps 11 samplers and cel
keeps 7. `GrassDraw` grows 400 → 416 bytes (new `colourClump` vec4 at byte 400); `GrassFragment`
grows 80 → 96 bytes (new `warmTint` vec4 at byte 80). Staging arrays in `render/Grass.fs`
(`vertexStaging` 400 → 416, `fragmentStaging` 80 → 96) and the two push sizes change with them.

**Storage**: `project.manifest` moves from **format 12 to 13**. `GrassDto` gains one optional
`Contrast : GrassContrastDto option` holding the colour clump fields, `WarmTint` and the nested
`Shading : GrassShadingDto`. Load accepts format 12 (absent `Contrast` → `Grass.defaultContrast`)
and format 13 (`Contrast` required); any other version is refused as today. Saving always writes
format 13 with `Contrast` present. The bundled `project.manifest` is rewritten at format 13.

**Testing**: `dotnet test test/Sugoi.Tests.fsproj` (xUnit) plus `glslc -Ishaders` compilation of
`shaders/grass.vert`, `shaders/grass-pbr.frag`, `shaders/grass-cel.frag` with recompiled `.spv`
binaries checked in. Headless coverage: `test/GrassTests.fs` for `GrassContrast` defaults,
validation (range and ordering), a `clumpColour` reference mirror and geometry-invariance;
`test/GrassIntegrationTests.fs` for format 13 round-trip, format 12 defaults, missing-contrast and
out-of-range refusal; `test/ProjectTests.fs` for the version gate and DTO round-trip;
`test/ShaderLibraryTests.fs` / `test/SelectionTests.fs` for shared-definition contrast edits being
one undo step with unchanged-value no-ops. GPU-only behaviour (clump contrast response, warm tint,
lean/slope response, live preview) is accepted visually with `quickstart.md`.

**Target Platform**: Linux desktop (primary), SDL3 GPU capable. Reference machine and camera route
as recorded in `specs/129-procedural-grass/quickstart.md`.

**Project Type**: Single desktop F# game/editor application with domain clusters (`core/`,
`render/`, `world/`, `state/`, `editor/`, `shaders/`). The feature touches the existing grass
shader chain, uniform packing, the pure grass module, the project codec and the grass controls in
the shared-shader editor.

**Performance Goals**: Retain the Spec 129 target (spec 131 SC-006): 60 FPS at 1920 × 1080 on
High, at least 95% of frames within 1/60 s over the fixed 60 s traversal of a 100 × 100 m meadow at
400 nominal blades/m². The change adds two uniform lanes, one `mix` in the vertex stage and one
vec3 read in the fragment stage; no per-frame allocation, no CPU geometry work, no patch rebuild.
Edits reach grass through the existing per-frame uniform push by the next displayed frame.

**Constraints**: Constants only — no painted/splat contrast bindings, no per-zone or per-placement
overrides, no MCP authoring. Blade geometry, selection, wind motion, painted bindings, colour mode,
tint, custom colour, distance blend, gamma and `MaxSlope` are untouched. Defaults must reproduce
today's appearance exactly. Every value finite and inside its documented range with ordering
invariants (sparse root > dense root, tips > roots, band low < high, softness < half band spacing,
diffuse floor < 1). A format 12 file loads with defaults; a format 13 grass definition missing its
contrast block or one of its fields is refused naming the definition and the setting.

**Scale/Scope**: One authored record with 20 values on an existing entity, two uniform lanes, three
shader files plus the shared grass include, one project-format increment, grass-section editor rows
and one reset button. No new module, `.fsproj` compile-order change, pipeline, sampler, texture,
paint role or zone data.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate | Assessment |
| --- | --- | --- |
| I. Minimalism | No speculative abstractions; only what the spec requires. | **Pass** — one `GrassContrast` record reuses the existing `GrassShading`; two uniform lanes; the existing grass editor row pattern, preview/commit helpers and shared-edit undo carry all fifteen controls plus reset. No new module, setting framework or paint binding. |
| II. Fail Loudly | Expected failures use `Result`/diagnostics; broken invariants fail fast. | **Pass** — `validateContrast` reports range/ordering violations explicitly, is called from `validateEffect`, and has a module-init fail-fast guard for the defaults; a format 13 definition without contrast fails decode with the definition and setting named; no silent substitution or clamping. |
| III. Spec-First | Feature implemented only under this spec. | **Pass** — work is limited to spec 131's contrast and lighting-shaping settings; painted contrast, per-placement overrides and MCP authoring are excluded. |
| IV. Data-Oriented Architecture | Records/DUs, structs for hot data, contiguous data. | **Pass** — `[<Struct>] GrassContrast` over the existing `[<Struct>] GrassShading`; values live on the authored `GrassEffect` record and travel in packed uniform vec4 lanes. |
| V. Minimise GC Pressure | Hot path avoids allocations. | **Pass** — the per-frame uniform push reads the effect's contrast struct and writes the same staging arrays; no new allocations, draws or CPU work per frame. |
| VI. Flat, Guard-First Style | Follow `AGENTS.md` flat guard-first conventions. | **Pass** — new validation/format code uses early-return guards and failure arms before success; touched F# keeps the flat style without reformatting unrelated code. |

**Post-Phase 1 re-check**: Pass. No constitution violations require Complexity Tracking.

## Project Structure

### Documentation (this feature)

```text
specs/131-grass-colour-contrast/
├── plan.md              # This file (/speckit-plan command output)
├── research.md          # Phase 0 decisions (D1–D10)
├── data-model.md        # Authored model, ranges, defaults, uniform/DTO mapping
├── quickstart.md        # Build/shader check, fixtures and SC-001–SC-007 acceptance guide
├── contracts/
│   ├── rendering.md     # Uniform/varying contract and shader-side equations
│   └── authoring.md     # Manifest format 13 DTO, legacy format 12 rule, validation and editor contract
├── checklists/
│   └── requirements.md  # Existing spec-quality checklist
└── tasks.md             # Task list generated by /speckit-tasks (not created by /speckit-plan)
```

### Source Code (repository root)

```text
Sugoi.fsproj             # unchanged file list and compile order (no new modules)
project.manifest         # rewritten at format 13 with the grass definition's contrast block at defaults
docs/
├── RENDERING_NOTES.md   # grass section: contrast settings now authored; format 13; defaults table
└── PROJECT_STRUCTURE.md # manifest format 12 → 13 note
core/
└── Grass.fs             # add [<Struct>] GrassContrast {ClumpBrightness, ClumpContrast, ColourGrouping,
                         # ColourPatchScale, WarmTint, Shading : GrassShading}, defaultContrast,
                         # range constants, validateContrast (module-init guard), clumpColour reference
                         # mirror and upper-bound ranges on validateShading; GrassEffect gains
                         # Contrast : GrassContrast; defaultEffect/validateEffect updated
render/
└── Grass.fs             # staging arrays 400→416 / 80→96; pushUniforms reads effect.Contrast:
                         # vertex colourClump lane at byte 400 (brightness, contrast, grouping, scale),
                         # densityScale.z and lean from effect.Contrast.Shading, fragment shading/banding
                         # from effect.Contrast.Shading, warmTint lane at byte 80; push sizes 416/96
shaders/
├── common/
│   └── grass.glsl       # grassColourClump takes the patch-scale argument; offset/seed and
                         # grassClump (0.21) unchanged
├── grass.vert           # GrassDraw gains vec4 colourClump; colour field sampled with the authored
                         # scale, mixed with clump by the authored grouping, vClump uses the authored
                         # brightness and contrast
├── grass-pbr.frag       # GrassFragment gains vec4 warmTint; warm transmission tint from the uniform
├── grass-cel.frag       # same warmTint addition as the PBR variant
└── grass*.spv           # recompiled grass binaries; other shader binaries unchanged
world/
└── Project.fs           # projectVersion 13; GrassShadingDto, GrassContrastDto, GrassDto.Contrast
                         # option; to/of-conversions with the definition name threaded for errors;
                         # load accepts 12 (defaults) and 13 (required), rejects others
editor/
└── SurfaceEditor.fs     # drawGrass gains "Colour contrast", "Shading contrast" and
                         # "Lighting shaping" rows, the backlight colour picker and one
                         # "Reset contrast to defaults" button, all through commitGrass/previewGrass
test/
├── GrassTests.fs        # contrast defaults/validation/mirror/invariance
├── GrassIntegrationTests.fs # format 13 round-trip, format 12 defaults, missing/out-of-range refusal
├── ProjectTests.fs      # version gate and DTO round-trip updates
├── ShaderLibraryTests.fs # shared-definition contrast edit one undo step, no-op on equal value
└── (format 12/13 project-text fixtures live inline in ProjectTests.fs and GrassIntegrationTests.fs)
```

**Structure Decision**: The feature stays inside the existing Spec 129/130 grass chain plus the
project codec and the shared-shader editor. Pure, headlessly testable values and reference math live
in `core/Grass.fs`; `render/Grass.fs` remains the only uniform packer; the three grass shaders keep
their bindings with two extra uniform lanes. Authored data sits on the existing `GrassEffect` inside
`Surface.LayeredSurface.Grass`, so every placement inherits it by construction and no zone or
placement DTO changes. The editor reuses the existing Grass block helpers (drag rows, preview on
drag, commit on release, shared-definition undo), so no new editor module is added.

## Delivery Order

1. **Pure authored model and reference math** — add `GrassContrast`, `defaultContrast`, range
   constants, `validateContrast` (with module-init guard), `clumpColour` and extended `validateShading`
   ranges to `core/Grass.fs`; add `Contrast` to `GrassEffect`/`defaultEffect`/`validateEffect`; extend
   `test/GrassTests.fs` (defaults equal documented constants, each range and ordering invariant
   rejected, `clumpColour` zero-contrast/identity/monotonicity/ratio behaviour, geometry invariance).
2. **Shader and uniform plumbing** — extend `grass.glsl`, `grass.vert`, `grass-pbr.frag` and
   `grass-cel.frag`; grow `GrassDraw`/`GrassFragment`; recompile the three `.spv` files; update
   `render/Grass.fs` staging sizes, offsets and `pushUniforms` to read `effect.Contrast` (including
   the densityScale SlopeBias and lean lanes) and push 416/96 bytes.
3. **Persistence** — add the DTOs and conversions in `world/Project.fs`, bump `projectVersion` to 13,
   accept 12 with `defaultContrast`, refuse 13 without contrast, thread the definition name into the
   error; update the bundled `project.manifest` and fixtures; extend `test/ProjectTests.fs` and
   `test/GrassIntegrationTests.fs` for round-trip, legacy defaults, missing-setting refusal and
   out-of-range refusal.
4. **Editor controls** — add the three labelled row groups, the backlight colour picker and the
   "Reset contrast to defaults" button to `drawGrass` in `editor/SurfaceEditor.fs`, all through the
   existing preview/commit helpers; add shared-edit tests (`test/ShaderLibraryTests.fs`,
   `test/SelectionTests.fs`) for one-undo-step commits, unchanged-value no-ops and reset semantics.
5. **Docs and validation** — update `docs/RENDERING_NOTES.md` and `docs/PROJECT_STRUCTURE.md`; run
   the full test suite, shader compilation check and the `quickstart.md` visual walkthrough.

## Complexity Tracking

No constitution violations; no tracking required.
