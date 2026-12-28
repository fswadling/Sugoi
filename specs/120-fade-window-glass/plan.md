# Implementation Plan: Distance-based window glass

**Branch**: `120-fade-window-glass` | **Date**: 2026-12-28 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/120-fade-window-glass/spec.md`

## Summary

Add a per-pane, one-directional distance fade for selected architectural glass. Each environment
layer carries a list of selected panes (part name + submesh range + an authored inside direction)
inside its existing `LayerSettings`. Outside the pane's authored room side, the pane's effective
opacity rises from its authored near appearance at 6 m or closer to fully opaque at 7 m or farther
using a smoothstep; on the inside side it always keeps its authored near appearance at every
distance. Only the pane's blended glass (`AlphaMode.Blend`) submeshes fade; frames, opaque/mask
submeshes, water, props, unselected glass and existing transparency/order/collision/streaming
behaviour remain unchanged.

The fade is evaluated in the static vertex/fragment shader from static per-instance pane parameters
and the existing camera-position uniform. Camera motion therefore causes no fade-driven instance
data writes or uploads and no per-frame managed allocations. Selection and persistence ride the
existing `LayerSettings`/`LayerSettingsSet`/staging/project paths with one optional project DTO
field. The editor exposes a per-part "Window fade" control and "Flip inside" action; the Midori
School scenario is authored to opt in its room-bounding panes.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing dependencies only — SDL3/SDL3-CS, SDL_gpu, System.Numerics,
Prime symbolic expressions, ImGui and xUnit. No new NuGet packages or native libraries. `glslc`
rebuilds the existing `shaders/static.vert.spv` and `shaders/static.frag.spv`.

**Storage**: `project.manifest` s-syntax via Prime. Add an optional `Panes` field to
`LayerSettingsDto` (omitted when empty); keep `projectVersion = 3` because the addition is
backward-compatible (existing v3 projects decode with no selections). Selection and inside
directions travel with `LayerSettings` through staging, scenarios, undo/redo and reset-to-source.
No new cache file, manifest or texture-cache format.

**Testing**: Headless xUnit using the existing device-free `TestSupport` fixtures and the existing
`EnvironmentLayerTests`, `EnvironmentBatchTests`, `SelectionTests`, `ZoneTests`, `GameplayStateTests`,
`ProjectTests`, `ScenarioForkTests` and `McpTests`, plus manual Midori validation in
[quickstart.md](./quickstart.md). Shader sources compile with `glslc`; rendering behaviour is
validated visually in the editor/play. Headless runs need no GPU or window.

**Target Platform**: Desktop Linux/Windows/macOS via SDL3 GPU (existing build); headless tests
require no GPU or window.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: After warm-up, fade evaluation and rendering allocate zero managed bytes per
frame over 600 camera-motion frames along the classroom frontage (SC-005). A fixed camera with an
unchanged scene performs zero fade-driven rebuilds or uploads. Camera motion performs zero
fade-driven instance updates (fade is computed in the shader from the camera uniform); existing
spec 116 transparent reordering/re-staging behaviour is unchanged and is explicitly excluded from
FR-007/SC-005's fade-driven/no-re-upload wording. Selecting/deselecting a pane marks only the
static batch dirty; only the dirty fill rewrites instance staging.

**Constraints**: Fade distances are fixed at 6 m (near authored appearance, 18% opacity for Midori)
and 7 m (effective opacity 100% retaining authored tint/texture, with albedo alpha overridden) with a
smoothstep zero-slope curve between them. One-directional: outside uses the distance rule, inside
always uses the authored near appearance; crossing the side switches immediately with no temporal
blend. Inside/outside comes solely from each selected pane's authored inside direction at runtime —
not layer bounds or room loading. Character position is irrelevant. Only blended glass submeshes
fade; opaque frames, mask/opaque materials, props and unselected panes are untouched. Existing
streaming, collision, window positions, open gaps and spec 116 transparent ordering/re-staging
remain unchanged. The editor may derive an initial inside direction from owning-layer geometry,
but the runtime uses only the pane-local value.

**Scale/Scope**: Existing layer capacities (512 parts per layer) and instance buffer growth rules
are unchanged. The unified static instance record grows from 112 to 160 bytes (48 bytes per static
instance). Midori School has 91 materials and hundreds of parts; selected panes are the room-bounding
window and glazed-door panes. No new source module, dependency or subsystem; pure helpers extend
`world/EnvironmentLayer.fs`.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Reuses `LayerSettings` (so existing `LayerSettingsSet`, staging, scenario, project and undo paths carry the data), the existing static shader/pipeline, instance buffer and `EnvironmentBatch` gather/upload contract. No new module, command variant, dependency or editor panel; only small pure helpers in `EnvironmentLayer.fs` and one Inspector section. |
| II. Fail Loudly | PASS | Malformed pane entries (non-finite/zero inside direction, invalid range, duplicate keys) are rejected on decode/editor validation; selections whose pane no longer resolves are reported through `Diagnostics` and kept in authored data rather than silently dropped; invalid bounds/eligibility is refused rather than guessed. |
| III. Spec-First | PASS | Derived from `specs/120-fade-window-glass/spec.md` and its 2026-12-28 clarifications; decisions recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `SelectedPane` and the render-side `PaneFadeParams` are `[<Struct>]` records; selections live in flat arrays; batch/transparent storage remains contiguous struct arrays scanned by index; no object graph or per-instance wrapper. |
| V. Minimise GC Pressure | PASS | Fade is computed on the GPU per instance from static attributes and the camera uniform, so camera motion allocates and uploads nothing. Selection matching runs only on the content-dirty fill path with linear scans over arrays and no closures. Headless allocation tests cover clean frames and camera motion. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the data model adds one optional struct array field to layer
settings, one optional DTO field, three per-instance vec4 attributes and shader uniforms; no
dependency, module or command additions violate the gates.

## Project Structure

### Documentation (this feature)

```text
specs/120-fade-window-glass/
├── spec.md                  # Feature specification (clarified 2026-12-28)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D11)
├── data-model.md            # Phase 1 entities, fields, invariants and transitions
├── contracts/
│   ├── pane-selection.md    # Selection model, identity, inside direction, validation, DTO
│   ├── rendering.md         # Instance layout, shader math, alpha mix, batch/gather/upload contract
│   └── editor-authoring.md  # Inspector/Selection/undo/diagnostics and Midori authoring
├── quickstart.md            # Headless and manual validation for US1–US3 and SC-001–SC-006
├── checklists/
│   └── requirements.md      # Spec quality checklist (16/16)
└── tasks.md                 # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
world/
├── Entity.fs                  # Add `SelectedPane` struct record; `LayerSettings.Panes`; update `defaultLayerSettings`
├── EnvironmentLayer.fs        # Pure pane helpers: validation, key matching, inside proposal, fade math,
│                              #   unresolved-pane reporting helper; constants 6 m / 7 m and smoothstep
├── EnvironmentBatch.fs        # `PaneFadeParams`; extend per-instance write (3 new vec4s); store fade
│                              #   params on `TransparentInstance`; match selected panes per part in dirty fill;
│                              #   extend PerDraw vertex uniform bytes with cameraPos; push 80 bytes
├── Zone.fs                    # `setLayerSettings` marks batch dirty when Panes changes and reports
│                              #   unresolved panes; activation/source-revision reconcile reports unresolved panes
├── Project.fs                 # `PaneSelectionDto`; optional `LayerSettingsDto.Panes`; conversions + validation
├── ZoneTemplate.fs            # (unchanged shape; `Settings` already carries Panes)
├── ScenarioZone.fs            # (unchanged; Settings capture carries Panes)
state/
├── Command.fs                 # (unchanged: reuse `LayerSettingsSet`)
├── Undo.fs                    # (unchanged: LayerSettingsSet and layer add/remove/reset carry Panes)
├── GameplayState.fs           # (unchanged: staging uses `template.Settings` including Panes)
editor/
├── Inspector.fs               # Part-level "Window fade" checkbox, inside readout and "Flip inside"
├── Selection.fs               # Pane enable/disable/flip helpers; commit one LayerSettingsSet step
render/
├── InstanceBuffer.fs          # Stride 112 -> 160 bytes; comments for the new per-instance attributes
├── Gpu.fs                     # Static pipeline instance pitch 160; locations 10–12 Float4 attributes
shaders/
├── static.vert                # Read fade attributes; compute side + OBB distance + smoothstep; output vFade
├── static.frag                # Mix blend alpha toward 1 by vFade; keep mask/opaque output unchanged
├── static.vert.spv            # Rebuilt with glslc
└── static.frag.spv            # Rebuilt with glslc
test/
├── EnvironmentLayerTests.fs   # Fade math/inside/validation/proposal headless assertions
├── EnvironmentBatchTests.fs   # Fade params, glass-only split, dirty/upload/allocation behaviour
├── SelectionTests.fs          # Toggle/flip/disable undo, linked/editable, unresolved diagnostics
├── ZoneTests.fs               # setLayerSettings pane dirty/validation, reconcile reporting
├── ProjectTests.fs            # Optional Panes DTO round-trip, invalid direction, v3 compatibility
├── ScenarioForkTests.fs       # Capture/fork/restage/reset/undo preserves selections
└── GameplayStateTests.fs      # Staging install restores selections and reports unresolved
project.manifest               # Authored Midori scenario: room-bounding panes opted in with inside directions
docs/RENDERING_NOTES.md        # Document the extended instance layout and shader fade path (spec 120)
```

**Structure Decision**: Existing flat cluster layout (`core` → `render`/`audio` → `world` → `state`
→ `editor` → `screen` → `Shell`) with no new module or compile-order entry. `SelectedPane` belongs
beside `LayerSettings` in `world/Entity.fs`; pure fade/selection math belongs in
`world/EnvironmentLayer.fs` (compiled after `Entity` and before `EnvironmentBatch`); rendering
extensions stay in `render/InstanceBuffer.fs`, `render/Gpu.fs`, `world/EnvironmentBatch.fs` and
`shaders/static.*`; authoring rides `editor/Selection.fs`/`Inspector.fs` and existing state commands.

## Complexity Tracking

No Constitution Check violations. No added project, dependency, module or command variant; the
per-instance layout growth is the minimum needed for shader-side evaluation without per-frame
upload work.
