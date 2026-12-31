# Implementation Plan: Generalised painted shader parameters

**Branch**: `128-paint-shader-parameters` | **Date**: 2026-12-31 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/128-paint-shader-parameters/spec.md`

## Summary

Extend the Spec 127 splat pipeline from texture-blend weights into a general four-channel painted
parameter field. Each channel gets a shared declaration (trimmed unique label plus `Blend` or
`Independent` role). Texture layers remain Blend consumers; layered PBR definitions gain optional
`Roughness` and `Metallic` scalar bindings that are either `Constant` or `Painted` through a declared
channel with zero/full endpoints and optional `OriginalMaterial` zero endpoint. Blend channels keep
proportional replacement across a shared 100% budget; Independent channels hold independent 0–100%
values and paint toward an explicit target coverage. Channel roles are resolved per painted target
across its effective slots, retained on the map for dormant channels, validated before shared edits
or assignments can change them, and persisted with the map metadata and scenario registration.

The existing four-byte sample storage remains unchanged: each byte is a channel value, with a
per-sample invariant that the sum of bytes whose role is Blend is at most 255; Independent bytes are
unconstrained. Paint math stays allocation-free, dirty-region uploads and the Spec 127 undo/patch,
target, registration, recovery and layer-array machinery are preserved. Rendering keeps 11 PBR / 7
cel samplers, reads raw channel coverage, uses only enabled texture Blend weights for material
blending, and evaluates roughness/metallic overrides after base/layer blending and before lighting.
A layered PBR definition with active parameter bindings keeps the layered technique even before any
paint map exists (using a shared zero-coverage splat sampler), so constants and explicit zero
endpoints apply immediately on assignment, first stroke, undo and Reset Paint; the base-technique
shortcut is used only when zero coverage is demonstrably equivalent. Shared definition edits and
assignment edits have distinct retained-role ownership, and role validation resolves stored paint and
assignment metadata even for unloaded/inactive/damaged targets.

## Technical Context

**Language/Version**: F# on .NET 10 (`Sugoi.fsproj`, `test/Sugoi.Tests.fsproj`).

**Primary Dependencies**: SDL3 / SDL_gpu (`SDL3-CS`), Dear ImGui, Prime symbolic expressions,
`TextureCompression` BC7/BC5, xUnit. No new external dependencies.

**Storage**: Project manifest format **11** in `project.manifest`. Format 11 adds per-definition
channel declarations and PBR scalar bindings, and per-paint-reference retained channel roles. Paint
pixels remain content-addressed raw RGBA8 blobs at `paint/<sha256>.splat`; roles are metadata in the
reference and do not change the blob hash. Format 10 is rejected; the bundled manifest and fixtures
move to 11.

**Testing**: `dotnet test test/Sugoi.Tests.fsproj` (xUnit) plus `glslc -Ishaders` compilation and
SPIR-V comparison for `shaders/layered.vert`, `shaders/layered-pbr.frag`, `shaders/layered-cel.frag`.
Pure role/binding/packing/validation tests are headless; GPU binding and pipeline tests use stand-in
GPU bindings or an SDL3 device where available.

**Target Platform**: Linux desktop (primary), SDL3 GPU capable.

**Project Type**: Single-desktop F# game/editor application with domain-clustered modules
(`core/`, `render/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `shaders/`).

**Performance Goals**: Paint appears by the next displayed frame; inner stroke sampling stays
allocation-free with one packed sample calculation per affected point; GPU paint uploads remain
dirty-region based; layer arrays remain cached and transactionally refreshed; layered rendering
keeps the same sampler counts and reuses uniform staging. A 20 × 10 metre field at default density
remains 640 × 320 samples.

**Constraints**: One four-channel map per target; shared slot declarations for a channel on a target
must agree on role; texture layers require Blend; combined Blend coverage is at most 100% and
Independent coverage is 0–100% independently; shared edits and assignments that make existing samples
invalid are rejected atomically with definition/channel/setting and placement identity; role-changing
edits fail when an affected target's stored paint/metadata is damaged or unavailable so safety cannot
be proven, while non-role edits remain allowed; effective material membership uses the loaded
submesh slice when resident and conservatively treats stored slot overrides plus any non-overridden
whole assignment as candidates for unloaded/damaged/inactive targets, rejecting role-changing edits
when candidates disagree and membership cannot be established (overrides covering every actual
material slot are inert when membership is known); shared definition edits update live and registered
role metadata while assignment edits update only the live target and capture/restore roles with the
assignment command, preserving registered scenarios until registration; a whole-environment-layer
shader reassignment updates every inheriting part's live roles, rejects the entire assignment if any
inheriting part becomes invalid, and captures/restores all changed live roles in one undo step
(registered metadata untouched); preflight for shared edits, assignment changes including whole-layer
reassignment, undo/redo and external reload computes the proposed state's binding requirements,
including newly introduced zero-coverage bindings and retained paint maps whose GPU texture was
evicted or holds an outdated/cancelled draft, stages missing or stale required paint textures from
proposed stored maps, verifies every required binding exists and matches the proposed map and rolls
back staged resources on failure before commit; assignment validation and conflict
rejection are foundational alongside shared-edit validation; role-change validation and
retained-role ownership/history are foundational prerequisites for role authoring in US1; layered
surfaces can be created without any project texture resource; parameter bindings are evaluated
without an allocated map (explicit/constant at free zero coverage; OriginalMaterial from underlying
material); `PaintRequirements` collects map-less parameterized pairs and its cache fingerprint
includes all active environment-part slices regardless of paint entries so shared binding edits
invalidate never-painted layers; existing Spec 127 texture-only definitions retain appearance,
proportional replacement and brush persistence;
cel surfaces do not expose roughness/metallic overrides; failed edits/strokes/registrations preserve
the last valid state; format 10 is not migrated.

**Scale/Scope**: Tens of texture resources and tens of painted targets per zone, maps up to 4096 on
the longest axis. Initial paintable settings are layered-PBR roughness and metallic. Arbitrary shader
source editing, colour/vector bindings, extra maps, grass generation, water and actor painting remain
out of scope.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate | Assessment |
| --- | --- | --- |
| I. Minimalism | No speculative abstractions; only what the spec requires. | **Pass** — extend existing `SplatMap`/`Surface`/`ShaderLibrary`/`PaintTarget`/`PaintStore` paths with one role/binding model and one validation helper; no parallel paint or rendering system. |
| II. Fail Loudly | Expected failures use `Result`/diagnostics; broken invariants fail fast. | **Pass** — invalid declarations, bindings, role conflicts, over-budget conversions, invalid assignments and damaged payloads return `Error`/diagnostics with definition/channel/setting/placement context; malformed internal state uses `invalidOp`/`failwith`. |
| III. Spec-First | Feature implemented only under this spec. | **Pass** — only Spec 128 scope; no grass generation, water, arbitrary shader source or actor painting. |
| IV. Data-Oriented Architecture | Records/DUs, structs for hot data, contiguous data. | **Pass** — compact `ChannelRole`/`ChannelRoles`, `Map` over contiguous byte array, fixed uniform block, immutable authored records and DTOs. |
| V. Minimise GC Pressure | Hot path avoids allocations. | **Pass** — `applyPackedSample` uses scalars/structs; channel validation and role resolution reuse arrays/lookups; rendering uses one 320-byte staging buffer and existing cached layer arrays; no per-frame map copies. |
| VI. Flat, Guard-First Style | Follow `AGENTS.md` flat guard-first conventions. | **Pass** — new helpers and touched paths use early-return guards, failure arms before success and flat continuations. |

**Post-Phase 1 re-check**: Pass. No violations require Complexity Tracking.

## Project Structure

### Documentation (this feature)

```text
specs/128-paint-shader-parameters/
├── plan.md              # This file
├── research.md          # Phase 0 decisions (D1–D10)
├── data-model.md        # Authored/runtime entities, roles, bindings, transitions
├── quickstart.md        # Build, test and editor acceptance guide
├── contracts/
│   ├── authoring.md     # Format 11 DTOs, declarations, bindings, paint roles, validation
│   ├── rendering.md     # Uniform block, texture blending, scalar evaluation, preserved samplers
│   └── editing.md       # Channel resolution, brush target math, UI warnings, validation/history
├── checklists/
│   └── requirements.md
└── tasks.md             # Task list generated by /speckit-tasks
```

### Source Code (repository root)

```text
Sugoi.fsproj             # compile order updated for world/PaintRoles.fs
project.manifest         # bundled manifest moved to format 11
docs/
├── PROJECT_STRUCTURE.md # module/compile-order and paint role documentation
└── RENDERING_NOTES.md   # 320-byte uniforms, scalar binding evaluation and requirements cache notes
core/
├── SplatMap.fs          # ChannelRole/ChannelRoles, Map/Reference roles, role-aware map validation,
│                        #      independent/Blend packed sample math, target coverage, patch payload
├── Surface.fs           # ChannelDeclaration, ScalarEndpoint/ScalarBinding, layered declarations and
│                        #      PBR roughness/metallic bindings, validation and helpers
├── ShaderLibrary.fs     # Validate layered declarations/bindings, texture uses/rewrite, required programs
render/
├── SurfaceBinding.fs    # 320-byte layered uniform push (roles + roughness/metallic bindings)
└── ../shaders/
    ├── common/layered-material.glsl # raw coverage, texture blend weights, scalar binding evaluation
    ├── layered-pbr.frag # base/layer blending then roughness/metallic override before lighting
    ├── layered-cel.frag # Blend-only texture mixing; ignores roughness/metallic overrides
    └── *.spv            # recompiled checked-in binaries
world/
├── PaintRoles.fs        # NEW: channel declaration/role resolution across target slots, consumer
│                        #      summaries, map-role validation and role-change checks
├── PaintTarget.fs       # target channel/label/role/consumer summaries, target coverage info,
│                        #      role conflict refusal and channel identity
├── PaintStore.fs        # LayeredBinding roles/bindings, zero-coverage empty-map sampler, neutral arrays
├── PaintRequirements.fs # include no-map layered targets with active parameter bindings
├── SurfaceResolver.fs   # layered technique selection for no-map bindings, role/assignment validation
├── EnvironmentLayer.fs  # PartPaint validation includes retained map roles and binding state
├── EnvironmentBatch.fs  # pass roles/bindings through layered draw bindings
├── Zone.fs              # paint operations retain roles; metadatas validation/updates
├── ShaderUses.fs        # stored-metadata validation across live/registered/unloaded/inactive targets
├── ScenarioZone.fs      # semantic paint equality includes retained roles
├── Project.fs           # format 11 DTOs/raw validation/load/save, paint role refs, damage handling
├── Entity.fs            # PropState.Paint/LayerSettings.PartPaints remain map owners
└── Assets.fs / ProjectTextures.fs # unchanged texture resource/reconciliation contracts
state/
├── Command.fs           # assignment/shared commands capture/restore retained roles; paint commands
├── Undo.fs              # preflight shared/assignment edits against stored paint roles, restore roles
├── EditorState.fs       # PaintBrush.TargetCoverage, stroke captured roles/target
├── GameplayState.fs     # shader library role refresh/validation and external reload
└── ScenarioFork.fs      # staging comparisons carry role metadata through templates
editor/
├── SurfaceEditor.fs     # texture-free layered creation, declaration name/role and binding rows
├── PaintTool.fs         # active consumed channels, role/target coverage, Blend/Independent stroke math
├── Inspector.fs         # channel names/colours/roles/consumers/settings/endpoints and target control
├── Selection.fs         # shared-edit/assignment validation including role conflicts and over-budget edits
├── ShaderPanel.fs       # definition editing via SurfaceEditor; no extra program UI
├── TexturePanel.fs      # texture use/rename/delete protection unchanged, covers declarations
├── ScenarioPanel.fs     # registration validation includes role/declaration rules
└── ../mcp/Tools.fs      # shared validation follows editor; no new paint MCP API
screen/
├── GameplayScreen.fs    # sync/binding refresh includes no-map parameterized bindings; no new API
└── ScreenManager.fs / Shell.fs # unchanged lifetimes
test/
├── SplatMapTests.fs     # roles, mixed-role invariants, independent target math, patches
├── SurfaceTests.fs      # declarations/bindings/validation/ranges/legacy defaults
├── ShaderLibraryTests.fs# layered validation, texture uses, definition edits
├── PaintRolesTests.fs   # NEW: target role resolution/conflicts/consumers/dormant checks
├── PaintTargetTests.fs  # channel/consumer summaries, target roles, role conflicts
├── PaintToolTests.fs    # independent targets, Blend/Independent warnings, undo/no-op, stroke lock
├── PaintStoreTests.fs   # 320-byte bindings, role/binding refresh, empty-texture layered arrays
├── PaintPersistenceTests.fs # format 11 persistence/damage and registered paint round-trips
├── EnvironmentBatchTests.fs # layered bindings, 320-byte uniform vectors and layer arrays
├── EnvironmentLayerTests.fs # layered layer resolution, binding refresh and streaming preservation
├── ProjectTests.fs      # format 11 DTO round-trip/raw validation/damage/unsupported version
├── SelectionTests.fs / ZoneTests.fs # shared/assignment validation, zone paint roles and commands
├── ScenarioTests.fs / ScenarioForkTests.fs # role metadata capture/restage/registration undo
├── McpTests.fs / GameplayStateTests.fs     # shared validation and external reload agreement
├── TestSupport.fs       # disposable paint fixtures/helpers
├── fixtures/paint/README.md # paint fixture inventory documentation
└── Sugoi.Tests.fsproj   # compile include for PaintRoles.fs tests
```

**Structure Decision**: Add `world/PaintRoles.fs` after `world/EnvironmentLayer.fs` (it consumes core
`Surface`/`SplatMap` declarations and slot definitions) and before `world/SurfaceResolver.fs`, so
resolution/validation is shared by target summaries, shared-edit validation, scenario validation and
the editor without circular dependencies. Keep `SplatMap.fs` before `Surface.fs`; extend the existing
`PaintStore`/`PaintTarget`/`EnvironmentBatch`/`SurfaceBinding` rendering path rather than adding a
parallel shader path.

## Delivery Order

1. **Core model and math**: `SplatMap` roles/map validation/independent+Blend packed math and target
   coverage; `Surface` declarations, bindings, validation and helpers; `ShaderLibrary` validation;
   role-aware tests.
2. **Validation, persistence and ownership**: `PaintRoles` resolution/consumers; target summaries
   and role-conflict refusal; format 11 DTO/raw validation/paint references; `Project` load/save
   damage handling; stored-metadata validation across live/registered/unloaded/inactive/damaged
   targets with effective-material-membership rules; shared-edit versus assignment (including
   whole-environment-layer) retained-role ownership/history; proposed-state preflight requirements
   for shared edits, assignments, undo/redo and external reload; Undo/MCP validation agreement.
   Role-change validation and retained-role history must be complete before any role authoring is
   exposed.
3. **Painting and editor authoring**: `EditorState` brush/stroke target/roles; `PaintTool` active
   channel/consumer selection, independent target math, warnings and preserved Spec 127 guards;
   texture-free layered creation and `SurfaceEditor` declaration/binding controls; `Inspector`
   channel/slot/setting/endpoint display and target coverage; `Selection` validation.
4. **Rendering**: extend layered uniform/bootstrap bindings (`PaintStore`, `SurfaceBinding`,
   `EnvironmentBatch`); update shaders for raw coverage, Blend-only texture mixing and PBR scalar
   binding evaluation; collect map-less parameterized requirements and invalidate cached
   requirements for all active environment-part slices; preflight proposed-state requirements for
   shared edits, assignments, undo/redo and external reload; compile and compare SPIR-V; keep cel
   ignoring roughness/metallic.
5. **Polish and acceptance**: docs (`docs/PROJECT_STRUCTURE.md`, `docs/RENDERING_NOTES.md`), bundled
   manifest format 11, full build/test suite, shader binary comparison, allocation/performance
   check and quickstart SC-001–SC-005 coverage.

## Complexity Tracking

No constitution violations. The only added module (`world/PaintRoles.fs`) centralises role/consumer
resolution and validation so editor, MCP, scenario registration and undo use one implementation
instead of duplicating target-slot and sample-budget checks.
