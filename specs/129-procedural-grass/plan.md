# Implementation Plan: Procedural grass rendering

**Branch**: `129-procedural-grass` | **Date**: 2026-12-31 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/129-procedural-grass/spec.md`

## Summary

Extend the Spec 124–128 layered surface model with an optional shared **grass effect** on a
layered PBR or cel surface, and add **zone wind** to zone staging. Imported, project-textured and
texture-blended shared ground are represented by the layered surface's imported-base, project-base
and texture-layer cases; plain shared shaders convert to layered surfaces as Spec 128 permits
(texture-free layered surfaces are already valid). Grass is rendered as
GPU-generated, opaque, double-sided, tapered blades: a deterministic CPU-built candidate lattice
is split into bounded, lazily generated grass patches (world-area distributed at the effect's maximum density clamped to the 400 blades/m² supported
limit, stratified priority, explicitly budgeted with deterministic eviction and
allocation-failure handling) and expanded into curved blades by a new vertex shader, filtered by
paint coverage, slope, density, global quality and camera distance, and shaded in a fragment
shader that evaluates the ground's blended albedo at the root (reusing the existing layered
material/paint bindings and no new textures). Enable, Disable and Remove are distinct undoable
grass operations; Remove releases consumers while preserving paint. Paint continues to use
the existing four named channels, roles, brush/erase/stroke rules and map ownership; grass settings
join the existing numeric painted-setting model; density/height/width/curvature/variation/wind
response are Constant or Painted with explicit endpoints and units/ranges. Wind direction, speed
and strength are authored per zone with a deterministic world-space gust field, edited undoably in
the Inspector, and persisted through zone staging/scenarios/format 12. A global Low/Medium/High/
Ultra grass quality setting plus continuous per-root distance LOD, expanded-bounds patch culling,
a sorted-priority draw prefix, explicit patch budgets/eviction and an early rendering performance
checkpoint keep the reference 60 FPS target honest while preserving stable roots.

## Technical Context

**Language/Version**: F# on .NET 10 (`Sugoi.fsproj`, `test/Sugoi.Tests.fsproj`).

**Primary Dependencies**: SDL3 / SDL_gpu (`SDL3-CS`), Dear ImGui, Prime symbolic expressions,
`TextureCompression`, xUnit. No new external dependencies. Grass reuses the existing 11-sampler
PBR / 7-sampler cel layered material bindings and paint maps; it adds no texture resource.

**Storage**: Project manifest format **12** in `project.manifest` (format 11 rejected). Adds
`Grass : GrassDto option` to `LayeredSurfaceDto` and `Wind : WindDto option` to `StagingDto`.
Paint maps, blobs, roles, texture resources and existing DTOs are unchanged. Root lattices live
only in runtime GPU/CPU buffers per zone and are never persisted; quality and wind time are
runtime-only (`GameplayState`).

**Testing**: `dotnet test test/Sugoi.Tests.fsproj` (xUnit) plus `glslc -Ishaders` compilation and
SPIR-V comparison for new `shaders/grass.vert`, `shaders/grass-pbr.frag`, `shaders/grass-cel.frag`
and the existing layered shaders. Pure grass validation/binding evaluation/root generation/density/
slope/LOD/wind math is headless; GPU pipeline/binding tests use the existing stand-in binding
pattern or an SDL3 device where available. `test/Sugoi.Tests.fsproj` gains `GrassTests.fs` and
extends the existing surface/paint/project/scenario/selection tests.

**Target Platform**: Linux desktop (primary), SDL3 GPU capable. The development machine, driver and
fixed benchmark route are recorded in `quickstart.md` for SC-005 repeatability.

**Project Type**: Single-desktop F# game/editor application with domain-clustered modules
(`core/`, `render/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `shaders/`).

**Performance Goals**: 60 FPS at 1920 × 1080 with grass quality High on the recorded development
system (Arch Linux, Intel Core i5-1235U, NVIDIA GeForce MX550 2 GB driver 620.85.02; integrated
Intel Iris Xe/Mesa 26.3.2 noted as fallback), in a 100 × 100 m meadow at 400 nominal blades/m²;
at least 95% of frames within 1/60 s (~16.67 ms) during a fixed 60 s traversal using the protocol
in `quickstart.md`. Explicit benchmark mode (`state/Benchmark.fs` + `Shell.fs`, CLI flag) disables
the 60 FPS software limiter, drives the fixed camera traversal and writes repeatable metrics; an
`--benchmark-early` preset uses fixed High-equivalent parameters and representative culling for
the early checkpoint after the basic US1 renderer (before editor/appearance work and without
depending on wind/LOD/prefix/quality-UI tasks), while `--benchmark-final` runs the complete feature
set for final SC-005 acceptance. Compute-generated per-blade/indirect drawing remains the
documented fallback if early measurements justify it. Accepted zone wind/shared edit/stroke
changes reach visible/brush-affected grass by the next displayed frame (see interactive painting
priority below). Steady-state grass gather/upload/draw reuses buffers and allocates nothing per
frame.

**Constraints**: Grass lives on `LayeredSurface` only (imported/project/texture-blended layered
ground and PBR/cel); enabling grass directly on a plain imported/project surface atomically creates
a layered base with default settings and **no added declarations**; Disable preserves
settings/paint, Remove releases consumers/preserves paint and converts a grass-only layered surface
back to its equivalent imported/texture expression; density range 0..400 blades/m² (zero allowed),
dimensions positive, curvature/variation/wind response normalised 0..1 (stored/manifest) and
displayed 0–100%, max slope 0–90° default 60°; a grass effect alone is layered content and makes
its painted channels consumers; roots must be deterministic, area-distributed in world units,
stable across frames/reloads/eviction/editor/playback, retained when density/quality increases and
fixed when height/width/curvature/colour/wind/quality/camera change; grass is generated as bounded
lazy patches over an **8 × 8 × 8 m placement-relative local XYZ partition** (local cell extents
adjusted by placement scale so cells are ~8 m in world; paint projection stays local XZ;
translation/rigid rotation reuse local roots unchanged, scaling/geometry regenerate
deterministically preserving world density; all triangles clipped to local XYZ cells before
allocation with half-open exclusive boundary ownership so every orientation, boundary-coplanar
planes and vertically stacked platforms are bounded without duplicates; directory retains full
`ClippedTriangles` for lazy generation and post-eviction regeneration (no geometry rescans) and
is counted in a per-directory 16 MiB cap with permanent failure vs temporary `BudgetBlocked`
auto-retry when budget becomes available (no per-frame failed allocation attempts); ≤32,768 roots and ≤2,048 triangles per patch;
compact 2 B/root floor-rounded CPU `PriorityLookup` with inclusive threshold bucket retained and
budgeted; 128 MiB per-zone / 256 MiB global budgets; desired-resident-set admission with
deterministic eviction and zero stationary over-budget churn; per-frame background caps;
allocation/upload failure skip with diagnostic; unpainted patches skipped) and
never as an unbounded full-surface maximum-density lattice; active-brush patches and newly
activated shared-edit patches rank ahead of background streaming with interactive caps so painting
or density activation into an uncached area updates within the affected area next frame, with
deterministic progressive completion when a stroke or activation exceeds the interactive budget; scalar-only layered surfaces remain valid after removing grass; only Remove
(not Disable) permits converting away from layered; hidden/unloaded/removed/ineligible surfaces produce no grass; damaged paint is never
treated as recovered zero; ground shading and existing Specs 123–128 behaviour are unchanged; one
global quality setting (runtime, default High); zone wind direction 0–360°, speed 0–20 m/s,
strength 0–1 (default strength 0 = still); global quality is session/runtime state (default High)
and not persisted; no dedicated grass shadow casting, character interaction, flowers or extra
vegetation types.

**Scale/Scope**: Tens of placements/grass-bearing submeshes per zone; maps up to 4096 on the
longest axis; reference meadow 100 × 100 m at 400 blades/m² (4,000,000 candidate roots worst
case, bounded into lazy patches and explicit memory budgets rather than all resident at once).
Grass effect settings on shared definitions; wind on zones; global quality. Out of scope:
character/object interaction, cutting/trails, dedicated grass shadows, flowers/other vegetation,
wind on non-grass elements and paint-editor redesign.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate | Assessment |
| --- | --- | --- |
| I. Minimalism | No speculative abstractions; only what the spec requires. | **Pass** — one optional grass effect on the existing layered surface, one zone wind value, one global quality enum; one new pure `core/Grass.fs`, one world batch (`world/GrassBatch.fs`) and one render helper (`render/Grass.fs`) following existing cluster roles; no parallel paint/role/texture system. |
| II. Fail Loudly | Expected failures use `Result`/diagnostics; broken invariants fail fast. | **Pass** — invalid grass/wind values, undeclared channels, unsupported surface switches and malformed format-12 DTOs return actionable errors; rejected edits preserve accepted state/history; internal buffer/range invariants use `invalidOp`/`failwith`. |
| III. Spec-First | Feature implemented only under this spec. | **Pass** — only the 129 grass/wind/quality scope; character interaction, shadows, other vegetation and extra paint modes are excluded. |
| IV. Data-Oriented Architecture | Records/DUs, structs for hot data, contiguous data. | **Pass** — authored records/DUs; packed 16-byte root records, bounded patch descriptors/directories and SoA/reused staging; compact zone/definition fields. |
| V. Minimise GC Pressure | Hot path avoids allocations. | **Pass** — root lattice built only on change; steady-state gather/upload/draw reuses reusable buffers/staging, prefix binary search and scalar root math; no per-frame map copies or instance allocations. |
| VI. Flat, Guard-First Style | Follow `AGENTS.md` flat guard-first conventions. | **Pass** — new validation/evaluation/planning helpers use early-return guards, failure arms before success and flat continuations; touched paths follow the same style. |

**Post-Phase 1 re-check**: Pass. No constitution violations require Complexity Tracking.

## Project Structure

### Documentation (this feature)

```text
specs/129-procedural-grass/
├── plan.md              # This file (/speckit-plan command output)
├── research.md          # Phase 0 decisions (D1–D11)
├── data-model.md        # Authored/runtime entities, ranges, lattice, persistence, state
├── quickstart.md        # Build/test commands, fixtures and SC-001–SC-006 acceptance guide
├── contracts/
│   ├── authoring.md     # Format 12 DTOs, grass/wind values, validation and paint consumers
│   ├── rendering.md     # Root lattice, GPU pipelines/uniforms, wind/LOD/shading/culling
│   └── editing.md       # SurfaceEditor/Inspector/MiscPanel controls, history and recovery
├── checklists/
│   └── requirements.md  # Existing spec-quality checklist
└── tasks.md             # Task list generated by /speckit-tasks (not created by /speckit-plan)
```

### Source Code (repository root)

```text
Sugoi.fsproj             # compile order: core/Grass.fs before core/Surface.fs; render/Grass.fs
                         # after StaticMesh/InstanceBuffer; world/GrassBatch.fs after EnvironmentBatch
project.manifest         # bundled manifest moved to format 12 (Grass None, Wind default/omitted)
docs/
├── PROJECT_STRUCTURE.md # new modules, compile order, format 12, grass/wind notes
└── RENDERING_NOTES.md   # grass lattice/pipeline/uniform/LOD/wind/benchmark notes
core/
├── Grass.fs             # NEW: GrassBinding/GrassEffect/GrassColourMode, defaults, ranges,
│                        #      validation, binding evaluation, WindSettings/validation, Quality
│                        #      table, 8m spatial-cell clipping/patch-directory/lazy patch root
│                        #      planner, priority lookup, desired-set/eviction/interactive math (pure)
├── Surface.fs           # LayeredSurface gains Grass option; layered-content rule; grass validation
├── ShaderLibrary.fs     # definition validation via Surface; reject switching grass away from layered
└── SplatMap.fs          # unchanged (existing channels/roles/maps)
render/
├── Gpu.fs               # GrassPbr/GrassCel pipeline creation (vertex storage+sampler, fragment
│                        #      2 uniforms, samplers 11/7, opaque double-sided depth pipeline)
├── Grass.fs             # NEW: shared blade template buffers, root/descriptor buffer helpers,
│                        #      grass uniform packing and patch instance draw
├── SurfaceBinding.fs    # reuse layered uniform push; optional shared sampler-assembly/uniform
│                        #      helper for grass draws (no change to existing ground output)
└── ../shaders/
    ├── common/grass.glsl            # NEW: shared blade/wind/LOD/lighting helpers
    ├── common/layered-material.glsl # shared ground-albedo helper for grass (ground output unchanged)
    ├── grass.vert                   # NEW: root/triangle lookup, eligibility, selection, blade expansion
    ├── grass-pbr.frag               # NEW: 11-sampler layered ground albedo + stylised grass shading
    ├── grass-cel.frag               # NEW: 7-sampler cel layered ground albedo + stylised grass shading
    └── *.spv                        # checked-in binaries; existing layered binaries re-verified
world/
├── PaintRoles.fs        # ChannelConsumer gains GrassSetting; grass consumers (PBR/cel, on/off)
├── PaintTarget.fs       # target summaries expose grass consumers/settings/endpoints to UI
├── PaintRequirements.fs # grass pairs/targets for painted and map-less slices, both lighting modes;
│                        #      damaged paint never treated as zero/recovered; cache invalidation
├── SurfaceResolver.fs   # grass lookup/suppression on diagnostic/damaged/ineligible slices
├── EnvironmentBatch.fs  # reuse shared layered sampler assembly; ground rendering unchanged
├── GrassBatch.fs        # NEW: per-zone spatial-cell patch directory/bounded cache (lazy relevant
│                        #      generation, 128MiB zone/256MiB global budgets, retained CPU
│                        #      priority lookup, desired-set admission/deterministic eviction,
│                        #      interactive brush priority, allocation-failure skip), expanded-
│                        #      bounds frustum culling, prefix draw data, upload/draw, counters
├── Zone.fs              # Zone.Wind, Zone.Grass batch; gather/release; staging capture/restore
├── ZoneTemplate.fs      # ZoneStaging.Wind
├── ScenarioZone.fs      # captureStaging/equality/semantic staging includes Wind
├── Project.fs           # format 12 DTOs (GrassDto/WindDto), raw validation, load/save, damage
├── ShaderUses.fs        # shared-edit validation agrees for grass-bearing definitions
├── Entity.fs            # prop/part paint ownership unchanged (reused)
├── PaintStore.fs        # map-less grass layered bindings and shared sampler assembly reuse
└── Assets.fs / ProjectTextures.fs # unchanged contracts
state/
├── Command.fs           # SetWind zone command (apply/undo) beside SetLight/SetSkydome
├── Undo.fs              # apply/undo SetWind; preflight unchanged validation agreement
├── EditorState.fs       # wind edit draft UI state if needed; no persisted quality
├── GameplayState.fs     # GrassQuality (runtime High), WindTime (advanced by Dt), zone creation Wind
├── Benchmark.fs         # NEW: benchmark mode parsing/presets (early/final), fixed camera traversal,
│                        #      timing/metrics capture/report; disables frame limiter via Shell
└── ScenarioFork.fs      # nothing grass-specific beyond staging Wind
editor/
├── SurfaceEditor.fs     # grass Enable/Disable/Remove (direct atomic Enable with no added
│                        #      declarations; Remove converts grass-only layered back), six
│                        #      constant/painted rows (units/ranges), max slope, colour mode
├── Inspector.fs         # grass consumer/channel/setting display; zone Wind section (SetWind)
├── PaintTool.fs         # active channels/consumer warnings include grass settings
├── Selection.fs         # shared-edit validation (grass switch guard, ranges), setWind/preview/commit
├── MiscPanel.fs         # global Grass quality combo (Low/Medium/High/Ultra, direct runtime write)
├── ShaderPanel.fs       # shared previews/edit path via SurfaceEditor; definition create/duplicate
├── ScenarioPanel.fs     # registration validation includes grass/wind staging
└── ../mcp/Tools.fs      # shared validation follows editor; no new grass MCP API
screen/
├── GameplayScreen.fs    # advance WindTime; gather/upload/draw grass in scene pass after opaque
│                        #      before transparent; pass zone wind/quality/camera/frustum/time
├── ScreenManager.fs     # unchanged lifetimes
└── ../Shell.fs          # benchmark mode flag wiring; disable 60 FPS limiter while benchmarking
test/
├── GrassTests.fs        # NEW: ranges/validation/eval/lattice/density/slope/LOD/wind/quality
├── SurfaceTests.fs      # grass effect validation, layered-content rule, surface-switch guard
├── ShaderLibraryTests.fs# grass definition validation, conversion rejection, preview/edit
├── PaintRolesTests.fs   # grass consumers (PBR/cel, enabled/disabled), roles/consumers
├── PaintTargetTests.fs  # grass channel summaries/endpoints
├── PaintToolTests.fs    # grass channels active, warnings, existing brush math/undo unchanged
├── PaintStoreTests.fs / PaintPersistenceTests.fs # grass pairs, map-less binding,
│                        #      damaged suppression, format 12 round-trip
├── EnvironmentBatchTests.fs / GrassBatchTests # ground rendering unchanged; grass culling/prefix/
│                        #      buffer lifecycle/next-frame updates/no per-frame allocation
├── ProjectTests.fs      # format 12 DTO/raw validation/round-trip/format 11 rejection
├── ScenarioTests.fs / ScenarioForkTests.fs / ZoneTests.fs / SelectionTests.fs # Wind persistence,
│                        #      staging equality, SetWind undo/redo, validation agreement
├── McpTests.fs / GameplayStateTests.fs # MCP/editor agreement; quality/wind time runtime
├── BenchmarkTests.fs    # NEW: arg/preset parsing, camera path, warm-up/timing/report math
├── ShaderPanelTests.fs  # shared controls
├── TestSupport.fs       # grass/wind fixtures/helpers
└── Sugoi.Tests.fsproj   # compile include for GrassTests.fs and related tests
```

**Structure Decision**: `core/Grass.fs` is compiled after `core/SplatMap.fs` and before
`core/Surface.fs` so `LayeredSurface.Grass` and surface validation can use the pure grass/wind
types, ranges, binding evaluation and root-lattice generator without circular dependencies.
`render/Grass.fs` sits in the render cluster after `StaticMesh.fs`/`InstanceBuffer.fs` (generic
GPU buffers/pipeline/draw, no world types). `world/GrassBatch.fs` sits after
`world/EnvironmentBatch.fs` and before `world/ZoneTemplate.fs`/`world/Zone.fs` (it consumes
`EnvironmentAsset`, `EnvironmentRender`, `EnvironmentLayer`, `SurfaceResolver`, `PaintTarget`,
`PaintStore`; `Zone` owns the batch). Existing `PaintStore.LayeredBinding`, sample/role machinery
and ground pipelines are reused rather than duplicated; `ShaderLibrary.tryEdit` gains the only
new conversion guard. The GPU root lattice is CPU-built for determinism/testability and expanded
on the GPU as required by the agreed rendering direction; it is never part of the project format.

## Delivery Order

1. **Core model, validation and patch planner**: `core/Grass.fs` (bindings/effect/ranges/defaults/
   validation/evaluation, wind settings/validation, quality table, deterministic patch-directory/
   lazy-patch root planner, patch limits/budgets/priority/eviction helpers); `Surface.fs` grass
   field/validation/layered-content rule; `ShaderLibrary` switch guard; update all existing
   `LayeredSurface` construction sites to compile at the Phase 2 checkpoint; headless `GrassTests`
   (including density across triangulations and patch budget/eviction/failure behavior) and
   surface/shader tests.
2. **Persistence and zone/scenario state**: format 12 DTOs/raw validation/load/save in
   `Project.fs`; bundled manifest and fixtures; `Zone.Wind`/`ZoneStaging`/`ZoneContents`/scenario
   capture/equality/fork; `SetWind` command/undo; Inspector wind section and Selection
   validation; tests for round-trip/registration/undo.
3. **Paint, roles and requirements integration**: `PaintRoles` grass consumers; `PaintTarget`,
   `PaintTool`, `Inspector` consumer display; `PaintRequirements` grass/map-less pairs for both
   lighting modes; damaged paint suppression; `PaintStore` reuse checks; tests.
4. **GPU rendering and bounded grass batch + early performance checkpoint**: `render/Gpu.fs` grass
   pipelines; shared blade template and GPU helpers in `render/Grass.fs`; shaders
   `grass.vert`/`grass-pbr.frag`/`grass-cel.frag` and `common/grass.glsl` plus the layered albedo
   helper; compile/compare SPIR-V; `world/GrassBatch.fs` 8 m spatial-cell directory/bounded lazy
   cache with retained priority lookup, desired-set admission/deterministic eviction,
   interactive-brush priority/progressive completion, allocation-failure handling,
   culling/prefix/upload/draw and `Zone` ownership/release; `GameplayState` WindTime/GrassQuality;
   `GameplayScreen` gather/upload/draw order and next-frame updates; `state/Benchmark.fs` +
   `Shell.fs` benchmark mode disabling the frame limiter; rendering/LOD/wind/culling/allocation
   tests. **Immediately after the basic US1 renderer, run `--benchmark-early`** (fixed
   High-equivalent parameters, representative culling, generation latency, memory, evictions,
   frame time, draw counts) before completing editor and appearance work; adopt
   compute-generated/indirect fallback or tune caps if measurements justify it.
5. **Editor, misc and MCP finishing**: `SurfaceEditor` grass controls; `MiscPanel` quality combo;
   `Selection`/`ShaderPanel`/`ScenarioPanel` validation and preview paths; MCP validation agreement;
   quality cycling and next-frame live update tests.
6. **Polish and acceptance**: update `docs/PROJECT_STRUCTURE.md` and `docs/RENDERING_NOTES.md`;
   update bundled manifest to format 12 with a grass/wind sample if appropriate; full build/test
   suite; shader binary comparison; run quickstart SC-001–SC-006 walkthrough and the final SC-005
   benchmark against the pre-established reference configuration; record final results and confirm
   60 FPS/95% frame-time target.

## Complexity Tracking

No constitution violations. The three new modules follow existing cluster boundaries:
`core/Grass.fs` keeps pure authored/runtime math headless-testable, `render/Grass.fs` keeps generic
GPU buffer/draw helpers out of the world domain, and `world/GrassBatch.fs` mirrors
`EnvironmentBatch` so zone ownership, lifecycle and release stay in one place. Roots are
CPU-baked deterministically into bounded lazy patches rather than a fully resident
maximum-density lattice; the GPU generates the blade geometry and shading. Compute-generated
per-blade/indirect drawing remains a documented, measured fallback (from the early performance
checkpoint) rather than a speculative upfront pipeline.
