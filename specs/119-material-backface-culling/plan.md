# Implementation Plan: Per-material backface culling

**Branch**: `119-material-backface-culling` | **Date**: 2026-12-28 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/119-material-backface-culling/spec.md`

## Summary

Honour the glTF material `doubleSided` declaration for static environments, room layers and
props in both editor and play. Add strict optional `doubleSided` parsing to the glTF material
record (absent defaults to single-sided; a non-boolean fails that asset's load with a diagnostic
naming the asset and material) and carry the resolved bit on the runtime static material.

Render static geometry with dedicated opaque and blended pipeline variants: no cull for
double-sided materials, back-face culling for normal single-sided placements, and front-face
culling for mirrored single-sided placements. The final world matrix determinant classifies each
instance, so mirror cancellation and collapsed placements behave without cross-instance effects.
The existing instanced batch is extended to group by `(submesh, facing class)`, preserving
instancing, frustum filtering, transparent ordering, draw-call accounting and steady-state
zero-allocation behaviour.

Finally, review the 122 school material candidates, record and obtain sign-off for the approved
set, update the maintained Blender sources and re-export the eight school assets, and validate
front/back visibility, picking/collision and actor/interface equivalence, backface rejection and
matched frame times.

## Technical Context

**Language/Version**: F# on .NET 10 (`net10.0`), built with the available .NET 11 SDK using
`DOTNET_ROLL_FORWARD=Major` in this environment.

**Primary Dependencies**: SDL3 / SDL_gpu (`SDL3-CS`), `System.Numerics`, existing shaders
(`shaders/static.vert.spv`, `shaders/static.frag.spv`), Jolt Physics (unchanged), xUnit for
tests. Blender 5.1 glTF exporter for the school source/export rollout.

**Storage**: glTF 2.0 assets (`.gltf` + `.bin` + textures) and maintained Blender `.blend`
sources on the local filesystem; review records and timing evidence under the feature directory.

**Testing**: xUnit via `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj`.
Parser/material/batch/facing tests are headless; visual culling, pixel rejection and timing
checks follow [quickstart.md](./quickstart.md).

**Target Platform**: Linux desktop SDL3 application (editor and gameplay share the scene
renderer).

**Project Type**: Desktop game and editor (single F# project with a test project).

**Performance Goals**: Demonstrate hardware backface rejection on approved solids with no
reproducible frame-time regression under matched library, gym and courtyard views. Record
median and p95 frame times and draw/instance counts over three warmed runs per configuration;
neutral results are acceptable and no fixed percentage speedup is required (FR-009, SC-004).

**Constraints**: No per-frame hot-path allocations; preserve instancing and existing batch
buffers; keep culling as pipeline state (no fragment-shader discard); do not alter picking or
collision; minimal source changes consistent with existing modules; malformed data fails loudly.

**Scale/Scope**: Eight school exports with 409 audited double-sided material entries: 122 initial
single-sided candidates (each needs a recorded disposition), 57 mixed-use entries and 230 other
review entries that must remain double-sided (FR-006 through FR-008, SC-002). Runtime change is
confined to static material parsing/plumbing, pipeline variants and the static environment batch.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

- **I. Minimalism — PASS**: The design extends existing modules and records only. No new
  subsystem, no shader changes, no editor controls, no speculative material-facing abstraction.
  Culling uses the existing static pipeline factory with one added parameter.
- **II. Fail Loudly — PASS**: A malformed `doubleSided` value fails the entire asset load with a
  diagnostic containing the path, material index, material name and raw value; there is no silent
  coercion or per-material fallback. Invalid placement classification is explicit (determinant
  sign), not guessed from transforms.
- **III. Spec-First — PASS**: `specs/119-material-backface-culling/spec.md` is complete,
  clarified on 2026-12-28, and its requirements checklist is 16/16 passing.
- **IV. Data-Oriented Architecture — PASS**: The batch keeps contiguous grow-only instance
  buffers and count/start/cursor arrays. The new facing class is a field on a `[<Struct>]` draw
  group and a struct-tuple dictionary key; mutation stays localized in the existing gather path.
- **V. Minimise GC Pressure — PASS**: Rendering stays allocation-free in steady state. Facing
  classification adds one world-matrix determinant per retained object only on content-dirty
  gathers; pipeline selection is a plain struct-field choice and no new per-frame objects are
  created.

Narrative subsystem principles (N-I through N-V): not applicable — this feature is outside the
narrative engine.

**Post-design re-check (after Phase 1)**: PASS. The generated [data-model.md](./data-model.md)
and [contracts](./contracts/material-facing.md) keep all state in existing records, add no
per-frame allocations, and make malformed input fail loudly. No complexity needs justification.

## Project Structure

### Documentation (this feature)

```text
specs/119-material-backface-culling/
├── plan.md                    # This file
├── research.md                # Phase 0 decisions (D1–D9)
├── data-model.md              # Phase 1 record/key model and invariants
├── quickstart.md              # Phase 1 validation guide
├── material-audit.csv         # Baseline school audit (existing)
├── school-decisions.csv       # Rollout dispositions per asset/material (created during rollout)
├── school-signoff.md          # Author approval record for the approved set (created during rollout)
├── validation.md              # Reload, rejection and timing evidence (created during validation)
├── contracts/
│   ├── material-facing.md     # Parsing, classification, pipeline, batch and draw contract
│   └── school-rollout.md      # Audit disposition, approval gate and source/export contract
├── checklists/
│   └── requirements.md        # Spec quality checklist
└── tasks.md                   # Phase 2 output (/speckit-tasks — not created by /speckit-plan)
```

### Source Code (repository root)

```text
core/
└── Gltf.fs                    # Add optional strict DoubleSided to Gltf.Material

render/
├── Texture.fs                 # Add DoubleSided to Texture.Material; update makeMaterial/defaultMaterial
└── Gpu.fs                     # Static pipeline cull modes; StaticPipelineSet/StaticPipelines/CullPipelines; release all

world/
├── Assets.fs                  # Pass Gltf.Material.DoubleSided into Texture.makeMaterial
└── EnvironmentBatch.fs        # DrawGroup registry keyed by (vertex buffer, mirrored); pipeline selection

screen/
└── GameplayScreen.fs          # Pass Gpu.StaticPipelines (StaticPipelineSet) to EnvironmentBatch.render/renderTransparent

docs/
└── RENDERING_NOTES.md         # Document sidedness pipeline/batching rules (update section 16)

test/
├── TestSupport.fs             # Update Texture.Material fixture with DoubleSided = false
├── TextureCompressionTests.fs # Update Gltf.Material literal and material-resolution checks
├── GltfTests.fs               # DoubleSided parse/default/malformed diagnostics
├── AssetsTests.fs             # Asset-local failure, neighbour usability, default material sidedness
├── EnvironmentBatchTests.fs   # Facing classification, mirrored/collapsed grouping and ordering
└── ViewportTests.fs           # Both-sides picking regression for single-sided surfaces
```

**Structure Decision**: Single existing F# project (`Sugoi.fsproj`) and existing test project
(`test/Sugoi.Tests.fsproj`). No new source or compile-order entry is required; every change is in
an existing module in its current cluster (`core` → `render` → `world` → `screen`). The Blender
sources and exported glTF payloads live outside the tracked source tree; their decisions and
verification live in the feature's rollout record.

## Design Highlights

Full rationale lives in [research.md](./research.md) and the contracts; the implementation
shape is:

- **Parsing** (`core/Gltf.fs`): read optional `materials[i].doubleSided` as JSON `True`/`False`/
  absent; otherwise `failwithf` with path, index, name and raw value.
- **Material plumbing** (`render/Texture.fs`, `world/Assets.fs`): `m.DoubleSided` flows to
  `Texture.Material`; `defaultMaterial` is single-sided; actor materials pass `false`.
- **Pipelines** (`render/Gpu.fs`): build no-cull, back-cull and front-cull variants for both
  opaque and blended static draws from one shader pair; expose `StaticPipelines : StaticPipelineSet`
  on `Gpu`; release all variants on destroy. `FrontFace` stays `CounterClockwise` with a single-point
  verification/flip in `createStaticPipelineWith` if the viewport convention disagrees with the
  front-panel check.
- **Facing + grouping** (`world/EnvironmentBatch.fs`): compute
  `world = model * OrientationMatrix * layerPlacement`; `mirrored = not DoubleSided && det < 0`;
  group by `(VertexBuffer, mirrored)`; preserve instancing, frustum decisions, transparent
  sorting and zero-count filtering. `render`/`renderTransparent` select the pipeline per group
  and bind only on change.
- **School rollout**: dispositions recorded per asset/material name with sign-off before editing
  maintained `.blend` sources; set `use_backface_culling` so the exporter writes
  `doubleSided: false`; re-export the eight assets; verify declarations, visuals and reloads.
  Only the 122 reviewed candidates may change; mixed-use and other review entries remain
  double-sided.

## Complexity Tracking

No Constitution Check violations; no complexity justification required.
