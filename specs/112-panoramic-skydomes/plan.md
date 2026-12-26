# Implementation Plan: Panoramic skydomes

**Branch**: `112-panoramic-skydomes` | **Date**: 2026-12-26 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/112-panoramic-skydomes/spec.md`

## Summary

Extend the spec 092 zone sky from an on/off procedural dome to three explicit modes — Disabled,
Procedural and Panoramic — carrying an assets-root-relative panorama reference, horizontal rotation
(0°, wrapped every 360°) and a bounded brightness multiplier (0–2). Panorama images are
discovered from a dedicated `assets/skies/` folder, validated as readable *exact* 2:1 images, and
rendered as a rotated equirectangular projection on the existing camera-centred sky sphere in a
new fragment shader; the procedural shader is unchanged. Residency reuses the spec 110/111
display-texture pipeline and refcounted loader, so compatible zone uses share one resident image,
rotation/brightness edits cause zero uploads, and a broken active reference draws the disabled
sky while reporting through the existing diagnostics surface. The Inspector offers mode, image,
rotation and brightness controls with live preview and one undo step per gesture; project saves
and scenario staging round-trip every field with legacy `Enabled` files mapped to
Procedural/Disabled.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing dependencies only — `SDL3-CS` (SDL_gpu + SDL3_image decoding),
`BCnEncoder.Net` 2.2.1 (via `TextureCompression`), `Prime` 11.5.2 (s-syntax project codec),
ImGui (cimgui) for the Inspector, and `glslc` to compile the new shader. No new NuGet packages.

**Storage**: `assets/skies/` project image folder for panorama sources; existing s-syntax
`project.manifest` DTO extended with optional sky fields; existing content-addressed derived
texture cache (v2) and texture report from specs 110/111 — no new cache format or file.

**Testing**: xUnit 2.9.2 headless tests; pure validation/normalization helpers, a decoder seam
(`Skydome.validateWith`) for unreadable-image cases, seeded derived cache + fake loader entries
for residency sharing/release, and device-free undo/persistence/staging tests. Visual acceptance
is manual per [quickstart.md](./quickstart.md).

**Target Platform**: Desktop Windows/Linux/macOS; the new pipeline uses the same SDL_gpu scene
pass, MSAA target and BC7/BC5 capability gate already required by spec 110.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: Rotation/brightness edits cause zero new texture compression or uploads;
a shared 4096×2048 display panorama occupies at most 11 MiB of resident texture payload across
two simultaneous compatible uses; per-frame sky reconciliation is a small present-zone scan with
no steady-state allocation and the sky draw reuses its uniform/binding buffers.

**Constraints**: Exact 2:1 aspect (no tolerance); brightness 0–2 inclusive, rotation finite and
wrapped; procedural shader and behaviour retained; disabled mode draws nothing; broken active
reference retains its reference, draws the disabled appearance and reports one diagnostic; no
selectable object, collider, lighting, shadow, reflection or extra procedural sun; `assets/skies`
only; project/scenario saves preserve all fields; headless verifiability for defaults, legacy
mapping, validation, undo/redo, zone isolation and persistence; the asset list is scanned at
project load (no live directory watching).

**Scale/Scope**: At most one sky per present zone; a handful of present zones; the recommended
panorama is 4096×2048 (other exact 2:1 sizes within existing project texture limits are valid);
the derived cache and texture report grow like any other display texture.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Extends existing modules (`render/Skydome.fs`, `world/Assets.fs`, `world/Zone.fs`, `world/Project.fs`, `editor/Inspector.fs`, `state/…`) and adds one shader/pipeline plus small pure helpers; no new subsystem, manifest kind, cache format or background framework. |
| II. Fail Loudly | PASS | Structural settings errors (panoramic without reference, out-of-range brightness, non-finite rotation) are rejected by validation and raise in the project decoder like existing physics fields; expected runtime failures (missing/corrupt/non-2:1 image) return `Error`/`Failed` values and surface through `Diagnostics.reportf` while drawing disabled — no silent fallback to another image. |
| III. Spec-First | PASS | Derived from `specs/112-panoramic-skydomes/spec.md` and its five 2026-12-26 clarifications; design recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `SkyMode` DU, `[<Struct>] Settings` and `Resident`, a small per-zone `Residency` DU, existing `ResidentKey` arrays/maps and no object graph; mutable residency is explicit and localized to the zone. |
| V. Minimise GC Pressure | PASS | Per-frame path compares references and reuses existing byte arrays/binding structs; reconciliation keeps the steady state allocation-free; texture preparation is off the hot path and cache-backed. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds no runtime hot-path machinery beyond a
present-zone comparison and a shader draw; the existing procedural path and cache/report owner are
reused.

## Project Structure

### Documentation (this feature)

```text
specs/112-panoramic-skydomes/
├── spec.md                  # Feature specification (clarified)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D8)
├── data-model.md            # Phase 1 entities, validation and state transitions
├── contracts/
│   ├── sky-settings.md      # Settings, modes, legacy DTO, undo, MCP surface
│   ├── sky-inspector.md     # Inspector controls, live preview, picker rejection
│   ├── panorama-residency.md# Discovery, resolution, validation, residency/sharing/diagnostics
│   └── sky-render.md        # Shader/uniform mapping, sampler, pipelines, draw selection
├── quickstart.md            # Headless and visual validation
├── checklists/
│   └── requirements.md      # Spec quality checklist (16/16)
└── tasks.md                 # Phase 2 output (/speckit-tasks command — NOT created here)
```

### Source Code (repository root)

```text
render/
├── Skydome.fs               # SkyMode/Settings/Resident/Residency; defaults; rotation/brightness
│                            #   validation; exact-2:1 validation helpers + decoder seam; sky
│                            #   sampler and reused binding; drawPanoramic; release sampler
├── Gpu.fs                   # Add SkydomePanoramicPipeline (create/destroy) beside the procedural pipeline
└── Texture.fs               # (unchanged) Texture.prepareWith/decode used by Assets
core/
├── TextureCompression.fs    # Add MaterialRole.Sky → TextureInterpretation.Display
└── TextureReport.fs         # Add role rank/name "sky"
shaders/
├── skydome_pano.frag        # NEW equirectangular panoramic fragment shader
└── skydome_pano.frag.spv    # NEW compiled SPIR-V
world/
├── Assets.fs                # discoverSkies (assets/skies scan), AssetManager.Skies,
│                            #   resolveSkyReference, validateSkyReference, acquireSkyWith/
│                            #   acquireSky/releaseSky, role report wiring
├── Zone.fs                  # SkyResidency field; reconcileSky; releaseSky; ZoneContents carries Skydome
└── Project.fs               # SkydomeDto optional fields; legacy mapping/validation; encode/decode
state/
├── Command.fs               # SetSkydome payload now carries the extended Settings (same variant)
├── EditorState.fs           # Transient sky gesture/pick error/pending-panoramic fields
├── GameplayState.fs         # Reconcile skies on staging/load; release on deleteZone/replaceZones
└── Undo.fs                  # Reconcile the restored sky after zone-delete undo (ZoneContents)
editor/
├── Selection.fs             # setSkydome (discrete) + previewSkydome/commitSkydomeGesture
└── Inspector.fs             # Mode combo, picker, rotation/brightness drags, live preview, errors
mcp/
└── Tools.fs                 # skydomeJson and set_zone_skydome expose new fields with validation
screen/
└── GameplayScreen.fs        # Per-frame sky reconcile; mode/residency-based sky draw selection
Sugoi.fsproj                 # Add skydome_pano.frag.spv to the shader copy target
test/
├── PanoramicSkydomeTests.fs # NEW: defaults/legacy/validation/undo/persistence/residency
├── SkydomeTests.fs          # Update for Mode/new fields
├── ProjectTests.fs          # New DTO round-trip and legacy Enabled mapping
├── ScenarioForkTests.fs     # Update sky fixture fields
├── McpTests.fs              # Update skydome JSON/tool assertions
├── TextureResidencyTests.fs # Add sky role/shared-resident coverage if needed
├── TestSupport.fs           # AssetManager.Skies field in fixtures
└── Sugoi.Tests.fsproj       # Register PanoramicSkydomeTests
```

**Structure Decision**: Keep the existing flat domain-cluster layout and one-directional compile
order. `render/Skydome.fs` already owns the authored sky value and renderer and sits below
`world/`, so the new value types, validation helpers, sky sampler and panoramic draw belong there.
The texture-centric residency belongs in `world/Assets.fs` (which owns the loader/texture table,
discovery and report) and the per-zone trigger in `world/Zone.fs`. `world/Project.fs` already owns
the s-syntax DTOs; `editor/` draws and commits through `state/`; `screen/` selects the draw and
runs the per-frame reconcile, mirroring `reconcileEnvironment`. No new top-level directory,
project or native component is introduced; the only new files are one shader pair and one test
module.

## Complexity Tracking

No Constitution Check violations to justify.
