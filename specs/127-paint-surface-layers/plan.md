# Implementation Plan: Paint surface layers with splat maps

**Branch**: `127-paint-surface-layers` | **Date**: 2026-12-31 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/127-paint-surface-layers/spec.md`

## Summary

Add a layered shader surface that combines a required Imported or project-texture base with one to four
channel-addressed project-texture layers (Red, Green, Blue, Alpha). Each standalone prop and placed
environment part owns at most one four-channel splat map capturing the coverage of those layers in the
target's local XZ footprint. Authors paint and erase coverage in the viewport with a physical-radius,
strength and hardness brush; the editor previews the exact footprint, accumulates the strongest
influence per point once per stroke, clips to the selected target, and commits or cancels a stroke
atomically. Splat weights live beside the placement (on the prop state or the owning layer's part
entries), are captured by scenario registration, are persisted as content-addressed binary payloads
under `paint/` beside the project manifest, and are resolved independently of shader and source
images. Rendering binds the base material plus four-slice layer texture arrays per map role and blends
base/layer material properties before lighting, with zero coverage resolving to the existing unlayered
base technique so unpainted surfaces remain identical.

## Technical Context

**Language/Version**: F# on .NET 10 (`Sugoi.fsproj`, `test/Sugoi.Tests.fsproj`).

**Primary Dependencies**: SDL3 / SDL_gpu (`SDL3-CS`), Dear ImGui (`native/cimgui` +
`cimgui_sdl3.cpp`), Prime symbolic expressions (`scvalue`/`scstring`), `TextureCompression` derived
BC7/BC5 codec, xUnit tests. No new external dependencies.

**Storage**: Project manifest format **10** in `project.manifest` (layered surface expression plus
paint references on prop `PropState` and layer `LayerSettings.PartPaints`). Paint payloads are
content-addressed raw RGBA8 binary files at `paint/<sha256>.splat` beside the manifest; source models,
project textures and asset manifests are never modified. Registry paint is captured on registration and
local unregistered paint stays in memory until registered.

**Testing**: `dotnet test test/Sugoi.Tests.fsproj` (xUnit). Pure map/math/validation/format/ownership
tests are headless; GPU binding, dirty upload and layered rendering tests use stand-in GPU bindings
where no device is available and the desktop SDL3 GPU path where a device exists. Shader SPIR-V checks
compile `shaders/layered.vert`, `shaders/layered-pbr.frag`, `shaders/layered-cel.frag` and compare
against checked-in binaries.

**Target Platform**: Linux desktop (primary), SDL3 GPU capable.

**Project Type**: Single-desktop F# game/editor application with domain-clustered modules
(`core/`, `render/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `shaders/`).

**Performance Goals**: Paint appears by the next displayed frame; during a drag the CPU work is bounded
by the brush footprint and sample density with no per-frame scratch allocations; GPU paint-map updates
upload only changed regions; rendering adds no per-frame binding-array or uniform allocations beyond
reused staging. A 20 × 10 metre field at default density is 640 × 320 samples; the longest axis is
capped at 4096 samples.

**Constraints**: Layered surfaces are opaque static geometry only (matching the existing texture
surface eligibility rule). Zero coverage MUST render as the corresponding unlayered surface under the
same lighting. Paint weights are independent of shader/library edits; changing/removing a shared layer
or texture preserves stored weights. Every stroke is one unified undo step; cancellation, misses and
unchanged strokes create no history or project writes. A failed stroke/upload, payload write or
registration preserves the last valid state and reports the failure. Registration undo changes only
registered scenario data while live paint remains untouched. Paint GPU entries are released/pruned when
a paint map is removed, reset, or its target/zone is deleted. Damaged/missing saved paint is retained
with a visible diagnostic, blocks registration and is recoverable by Retry Load (damaged only) or
Reset Paint. Active strokes refuse undo/redo and scenario registration, suspend external polling
for the whole stroke and resume against the latest file after commit/cancellation, and cancel before
any operation that could capture, replace or invalidate the target or its owning layer/settings
(delete/duplicate, layer/scenario reset or fork, MCP edits), consistently across editor and MCP
paths so a draft never enters another command's captured state. Failed multi-map registrations may
leave unreferenced content-addressed blobs while the previous manifest, referenced payloads, live
state and history remain intact. Occlusion is tested at the brush
centre (the footprint may extend beneath neighbouring geometry on the selected target). Scenario
staging/fork comparisons use semantic paint equality so identical restored pixels do not restage.
Preserve existing render/lighting behaviour and residency/accounting.

**Scale/Scope**: Project with tens of texture resources and tens of painted targets per zone; typical
maps are at or below 4096 samples on the longest axis. Each layered definition binds base 2D slots
plus four-slice `TextureType2DArray` maps for the four channels, keeping PBR at 11 fragment samplers
and cel at 7, within SDL GPU's 16-sampler stage limit. Layer arrays are prepared lazily from
retained source pixels, resampled to common role dimensions with one array-wide selected format,
cached by source resources/role/dimensions/format and transactionally replaced on edits.
Manual remapping, resizing existing paint, wall/arbitrary mesh painting and multi-part strokes remain
out of scope.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate | Assessment |
| --- | --- | --- |
| I. Minimalism | No speculative abstractions; only what the spec requires. | **Pass** — one pure `SplatMap` model/math module, one runtime paint store, one target-resolution helper and one editor tool. Layering extends the existing expression/resolver/batch path rather than introducing a parallel renderer. Deferred work (grass blades, terrain, runtime painting, resizing) stays out. |
| II. Fail Loudly | Expected failures use `Result`/diagnostics; broken invariants fail fast. | **Pass** — invalid channel/slot definitions, zero-width targets, missing/damaged payloads, unreadable references, unavailable GPU uploads and blocked registration return `Error`/diagnostics with target/reason; impossible states (missing map for a patch, malformed internal key) fail with `invalidOp`/`failwith`. |
| III. Spec-First | Feature implemented only under this spec. | **Pass** — plan implements `specs/127-paint-surface-layers/spec.md` only; no grass generation, runtime painting, procedural terrain or mult-part strokes. |
| IV. Data-Oriented Architecture | Records/DUs, structs for hot data, contiguous data. | **Pass** — `SplatMap.Map` is an immutable reference-equality value over a contiguous `byte[]` RGBA8 sample array; brush/stroke state uses arrays and structs; resolved entries carry compact keys; scenario/command payloads are immutable values. |
| V. Minimise GC Pressure | Hot path avoids allocations. | **Pass** — per-stroke draft/influence arrays are allocated once per stroke, not per frame; layered render reuses one staging binding array and reusable uniform bytes; paint GPU uploads use dirty rectangles; no full-map copies per drag frame. |
| VI. Flat, Guard-First Style | Follow `AGENTS.md` flat guard-first conventions. | **Pass** — new modules and touched paths use early-return guards, failure arms before success, flat happy paths and consistent single-line spacing. |

**Post-Phase 1 re-check**: Pass. No violations require Complexity Tracking.

## Project Structure

### Documentation (this feature)

```text
specs/127-paint-surface-layers/
├── plan.md              # This file
├── research.md          # Phase 0 decisions (D1–D11)
├── data-model.md        # Authored/runtime entities, weights, ownership and transitions
├── quickstart.md        # Build, test and editor acceptance guide
├── contracts/
│   ├── authoring.md     # Format 10, layered surface DTO, paint blobs, validation, registration
│   ├── rendering.md     # Techniques, samplers/uniforms, blending math, zero-coverage resolution
│   └── editing.md       # Brush math, hit testing, stroke lifecycle, controls and diagnostics
├── checklists/
│   └── requirements.md
└── tasks.md             # Generated task breakdown with dependencies and parallel opportunities
```

### Source Code (repository root)

```text
core/
├── SplatMap.fs          # NEW: PaintChannel, Map (RGBA8 weights, reference equality), Reference/Paint,
│                        #      sample math, brush/segment influence, quantized replacement, payload
│                        #      hashing/encoding, paint changes (create/remove/patch) and validation
├── Surface.fs           # Layer surface expression (base + four optional channel slots), validation,
│                        #      technique tags, helpers, paths, window/layered guards
├── ShaderLibrary.fs     # Layered definition validation, required programs, texture refs/rename uses
├── TextureLibrary.fs    # (existing resource model; helpers reused by layered validation)
├── Input.fs             # (bracket keys for the in-viewport radius shortcut)
render/
├── Texture.fs           # clamp sampler / raw RGBA8 paint texture + 4-slice layer-array creation helpers (shared format)
├── SurfaceBinding.fs    # layered sampler count (11/7) / uniform push / bind, pipeline selection, reusable bindings
├── Gpu.fs               # layered pipelines, copy-region and array-layer upload support, pipeline release
├── layered.vert         # NEW: local XZ splat UV + metric project-texture coordinates + imported UV
├── layered-pbr.frag     # NEW: splat-weighted material blend then PBR lighting
├── layered-cel.frag     # NEW: splat-weighted material blend then cel lighting
├── common/layered-material.glsl # NEW: uniform block, samplers, weights, base/layer material blending
├── *.spv                # checked-in compiled SPIR-V binaries
world/
├── Entity.fs            # PropState.Paint; LayerSettings.PartPaints (keyed like PartSurfaces)
├── EnvironmentLayer.fs  # part-paint entry lookup/add/remove/rename helpers and validation
├── PaintStore.fs        # NEW: GPU paint textures and cached/transactional four-slice layer arrays,
│                        #      layered binding view, blob file read/write, dirty-region sync, diagnostics, release
├── PaintTarget.fs       # NEW: unique target identity/key (ambiguous part refusal), local bounds/scale,
│                        #      ray hit, channel/slot summary, layered stack inspection, paint get/set helpers
├── SurfaceResolver.fs   # layered resolved entries (zero coverage -> base technique), eligibility
├── EnvironmentBatch.fs  # draw-group layered/paint keys, layered draw path/diagnostic fallback
├── Zone.fs              # paint get/set, first-map slice refresh, part rename/delete/duplicate/reload,
│                        #      capture/stage and target resolution wiring
├── ZoneTemplate.fs      # (existing staging; paint rides PropState/LayerSettings)
├── ShaderUses.fs        # layered reference validation/rewrite paths (delegated to ShaderLibrary)
├── Project.fs           # format 10 DTOs, layered expression, paint refs, blob load/save, diagnostics
└── EnvironmentAsset.fs  # (existing CPU positions retained for paint ray hits)
state/
├── Command.fs           # PropPaintSet/PartPaintSet, placeOf/apply/undo wiring
├── Undo.fs              # paint step application, validation outcomes, scenario/paint separation
├── EditorState.fs       # paint mode, brush settings, density drafts, stroke/preview transient state
├── GameplayState.fs     # PaintStore ownership, reconcile calls, external-reload paint validation
├── ScenarioFork.fs      # (staging/fork carry paint through standard templates)
├── SharedState.fs       # (existing asset/device references)
editor/
├── PaintTool.fs         # NEW: paint interaction, hit/clip/brush preview, stroke commit/cancel,
│                        #      Reset Paint/Retry Load, brush/density/channel controls, diagnostics
├── SurfaceEditor.fs     # layered surface creation/edit controls (base, four channels, tiles)
├── ShaderPanel.fs       # navigate/edit layered definitions, texture usage display
├── TexturePanel.fs      # uses/rename/delete protection now see layered base/layer references
├── Inspector.fs         # paint section, effective layered stack, Reset Paint for any stored map
├── Selection.fs         # paint command/reset helpers, copy/reset interactions, validation entry points
├── Spawning.fs          # duplicate copies a part's paint entry (and prop paint via PropState)
├── ScenarioPanel.fs     # registration preflight: damaged-paint refusal + payload writes
├── Viewport.fs          # (existing ray/circle helpers reused by PaintTool overlay)
├── Editor.fs            # paint update/escape/shortcuts, paint mode gating of selection/gizmo
└── ../mcp/Tools.fs      # shared registration validation includes paint rules (no new paint MCP API)
screen/
├── GameplayScreen.fs    # paint store sync before draw, layered binding view, brush overlay
├── ScreenManager.fs     # open/install paint store on project load
└── ../Shell.fs          # release PaintStore before Assets.release / device teardown
shaders/
├── layered.vert / layered-pbr.frag / layered-cel.frag
├── common/layered-material.glsl
└── ../Sugoi.fsproj      # compile order: SplatMap before Surface; PaintStore/PaintTarget/PaintTool;
                         # shader CopyShaders entries; checked-in .spv binaries
test/
├── SplatMapTests.fs     # NEW: dimensions, weights, brush math, accumulation, deltas, hashing/payload
├── PaintStoreTests.fs   # NEW: blob IO, GPU bindings/dirty upload, release, diagnostics
├── PaintTargetTests.fs  # NEW: target keys/bounds/transforms, slot channels, ownership lifecycle
├── PaintToolTests.fs    # NEW: interaction/stroke/cancel/undo/density/reset behaviours
├── ShaderLibraryTests.fs# layered validation/rewrite/required-program/format-10 additions
├── ProjectTests.fs      # format 10 paint refs, blob loading/damage, external reload cases
├── ScenarioTests.fs     # capture/registration/undo separation, damage blocking, reset
├── ScenarioForkTests.fs # paint/register/repaint/undo/fork staging identity preservation
├── GameplayStateTests.fs / McpTests.fs # polling suspension, registration validation agreement
├── EnvironmentBatchTests.fs / SurfaceTests.fs # layered resolution/grouping/eligibility
└── Sugoi.Tests.fsproj   # compile includes for new tests
```

**Structure Decision**: Add `core/SplatMap.fs` before `core/Surface.fs` so the layered expression can
reference `PaintChannel` and channel math remains dependency-free. Add `world/PaintStore.fs` after
`world/ProjectTextures.fs` (it consumes core libraries, `render/Texture` and project texture bindings;
`Project` and `GameplayState` consume it), then `world/PaintTarget.fs` after
`world/SurfaceResolver.fs` (target/channel resolution over live zone values). Add `editor/PaintTool.fs`
after `editor/Viewport.fs` and before `editor/Inspector.fs` so the Inspector can draw its controls and
`Editor` can drive it. Keep every module in its existing domain cluster; no new project boundary.
Rendering uses the existing `ResolvedEntry`/`EnvironmentBatch`/`SurfaceBinding` path with added
`LayeredKey`/`PaintKey` fields and a reusable binding view.

## Delivery order

1. **Pure model and persistence**: `SplatMap` map/weights/brush/delta/payload logic, `Surface` layered
   expression and validation, `ShaderLibrary` reference/rewrite/required-program updates, format 10
   `Project` DTOs and blob-aware load/save, bundled manifest version bump and test fixtures. Tests for
   channels, weights, dimensions, hashing, round-trip, unknown/duplicate channels and texture refs.
2. **Ownership, undo and registration**: `PropState.Paint` / `LayerSettings.PartPaints`, target key and
   resolution helpers, `Zone` get/set/rename/delete/duplicate/layer-reload paths, paint commands and
   undo/redo, semantic paint equality for scenario staging/fork (`sameSnapshot`), content-addressed
   payload preflight, damaged-paint diagnostics, unresolved stored environment part recovery and
   external-reload rejection. Tests for ownership independence, linked-layer reload, scenario undo
   separation, paint→register→repaint→undo→fork identity preservation, first-stroke undo/redo, reset
   and refusal cases.
3. **Rendering and GPU paint store**: layered shaders and SPIR-V, `Gpu` pipelines/copy-region/array
   upload, `SurfaceBinding` layered uniform/sampler binding (11/7), `PaintStore` GPU textures/layer
   arrays/bindings/dirty sync with transactional replacement, imported-normal convention preservation,
   `SurfaceResolver` zero-coverage base technique and layered entries, `EnvironmentBatch` group keys
   and draw path, `GameplayScreen` sync/view wiring. Tests for zero-coverage and imported-normal
   equivalence, sampler layouts, array preparation/cache/rollback, group keys, damaged/unavailable
   diagnostics and release.
4. **Editor authoring and interaction**: `SurfaceEditor` layered controls, `PaintTool` target/brush
   controls and viewport stroke/preview, Inspector paint section, Reset Paint for retained maps and
   Retry Load only for damaged paint (including unresolved stored environment part entries), radius
   shortcut, escape/selection/mode cancellation, mid-stroke setting lock, core active-stroke interaction
   guard (undo/redo refusal, cancel before capturing/invalidating operations, polling suspension),
   duplicate/rename/delete paint copying, TexturePanel/ShaderPanel usage display and editing hooks.
   Tests for stroke lifecycle, undo steps, no-op misses/cancellations, active-stroke protection,
   density display and channel/slot warnings.
5. **Integration and acceptance**: `ScreenManager`/`Shell` lifetime, MCP registration path and
   scenario/MCP active-stroke integration, shared validation and external-reload polling
   suspension/resume paths, transactional library-history preflight (`HistoryRefused`), acceptance
   fixtures for all SC-001–SC-008 scenarios, shader binary checks and `quickstart.md` walkthrough.

## Complexity Tracking

> Only filled when the Constitution Check has violations that must be justified.

No violations. SDL GPU's 16-sampler stage limit is respected by binding the four layer channels as
`TextureType2DArray` slices (11 PBR / 7 cel samplers) instead of separate per-layer sampler sets;
the array preparation decision is documented in [contracts/rendering.md](contracts/rendering.md) and
[research.md](research.md) D10.
