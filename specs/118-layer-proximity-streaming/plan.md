# Implementation Plan: Layer proximity streaming

**Branch**: `118-layer-proximity-streaming` | **Date**: 2026-12-28 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `specs/118-layer-proximity-streaming/spec.md`

## Summary

Replace the authored per-layer `Loaded` flag with two mutually exclusive streaming modes: `Manual`
(carrying the editor's loaded boolean) and `Proximity` (carrying load and unload margins plus a dwell
time). Proximity derives each layer's world-space AABB from
lightweight source-asset bounds metadata — parsed from the glTF JSON scene node transforms and
primitive accessor bounds without decoding payload geometry, textures or GPU resources — and uses
3D point-to-AABB distance to the active zone's bound player to derive runtime wanted state. The
existing request/pin/pump/reconcile lifecycle consumes that runtime wanted state in place of
`Settings.Loaded`; wanting a layer restores it from the shared cache or loads it asynchronously,
and no longer wanting it tears it down and unpins its source for the existing lazy budget eviction.
Proximity evaluation is per-frame, zero-allocation and non-blocking, with load/unload hysteresis and
a dwell timer. The change removes `Loaded` from settings, staging and project DTOs, introduces
`Manual`/`Proximity` in the Inspector, updates editor/MCP readouts and selection gates,
and persists the modes and carried settings through staging, scenarios, undo/redo and project
files (project format version 3; no legacy `Loaded` migration).

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing dependencies only — SDL3/SDL3-CS, SDL_gpu, Jolt (unchanged and not
used for bounds), Prime symbolic expressions, xUnit. No new NuGet packages, native libraries,
shaders or modules; the `Sugoi.fsproj` compile order is unchanged.

**Storage**: `project.manifest` s-syntax via Prime. `LayerSettingsDto` replaces `Loaded` with
`Streaming` (`LayerStreamingDto`: `Manual of Loaded : bool | Proximity of LayerProximityDto`)
and bumps `projectVersion` to 3. No legacy `Loaded` field or migration is kept. Environment asset
bounds metadata is derived at scan time from the glTF JSON; no new cache file or manifest field.

**Testing**: Headless xUnit using the existing device-free `TestSupport` fixtures and
`EnvironmentLayerTests`/`GameplayStateTests`/`ZoneTests`/`SelectionTests`/`ProjectTests`/
`ScenarioTests`/`ScenarioForkTests`/`McpTests`/`ViewportTests`/`EnvironmentBatchTests`/`GltfTests`,
plus manual editor validation in [quickstart.md](./quickstart.md). Tests run with
`DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj`.

**Target Platform**: Desktop Linux/Windows/macOS via SDL3 GPU (existing build); headless tests require
no GPU or window.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: Proximity evaluation and wanted-state reconciliation allocate zero managed
memory per frame over 600 frames with 17 layers (SC-008); wanted-set changes bump `LayersRevision`
only when a layer's runtime wanted bit flips; no frame, zone-transition, simulation or cue waits
(FR-008, SC-002).

**Constraints**: Bounds metadata is computed once per environment asset at scan time from JSON only;
no `.bin` payload, texture decode, GPU or Jolt query. Proximity uses source asset bounds + layer
placement, including for editable layers; per-part edits do not alter the region. Gameplay is never
gated on loading and no placeholder collision is created. All wanted layers stay protected even over
budget; the engine does not cap, rank or reject them. Residency protection is active-zone scoped.
Existing visibility/collision semantics, async loading, lazy eviction and camera culling remain.

**Scale/Scope**: Any number of layers in any present zone; the 17-layer fixture mixes all modes.
Standalone props, actors, waypoints, triggers, light and sky are unaffected. Explicit trigger/cue
layer operations, neighbour prefetch, movement gating, collision proxies and per-part bounds are
out of scope.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Reuses the existing request/pin/reconcile/residency lifecycle; adds one DU setting, one pure helper set, one JSON-only bounds reader and one per-frame update pass. No new module, subsystem, dependency or compile-order entry; no legacy migration path. |
| II. Fail Loudly | PASS | Invalid proximity settings are refused (`Result` in editor path, validation at decode); malformed/missing source bounds fail the asset load path and surface as `Failed` on a wanted layer rather than silently defaulting to always-loaded. |
| III. Spec-First | PASS | Derived from `specs/118-layer-proximity-streaming/spec.md` and its 2026-12-28 clarifications; decisions recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `LayerProximity` is a `[<Struct>]`; `LayerSettings` and `EnvironmentLayer` stay structs; runtime wanted/dwell are inline struct fields; `LayerStreaming` is a compact DU matched by value; AABB math is pure `Vector3`/`Gltf.Bounds` arithmetic. |
| V. Minimise GC Pressure | PASS | Per-frame proximity update is indexed loops over the layer array with no list/closure allocation; wanted/dwell fields are inline; `refreshPinned` remains reference-cached; 600-frame zero-allocation test extended to mixed modes. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds a struct payload, runtime inline fields, pure
helpers and one JSON-only metadata reader; no gate violation appears after the data model and
contracts are fixed.

## Project Structure

### Documentation (this feature)

```text
specs/118-layer-proximity-streaming/
├── spec.md                  # Feature specification (clarified)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D8)
├── data-model.md            # Phase 1 types, DTOs, invariants and transitions
├── contracts/
│   ├── layer-model.md       # Streaming modes, bounds metadata, proximity math, labels/status
│   ├── residency-streaming.md # Per-frame update, wanted/pin/request/reconcile, hysteresis, budget
│   ├── editor.md            # Inspector, Selection/Undo/Outliner/MCP, validation and undo
│   └── staging-persistence.md # Staging/scenario/zone contents, Project DTO v3
├── quickstart.md            # Headless and manual validation for US1–US4 and SC-001–SC-010
├── checklists/
│   └── requirements.md      # Spec quality checklist (16/16)
└── tasks.md                 # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
core/
├── Gltf.fs                    # New JSON-only `loadBounds : string -> Bounds`: scene node transforms +
│                              #   POSITION accessor min/max, union of rendered primitives, validation
world/
├── Entity.fs                  # `LayerProximity`, `LayerStreaming` (`Manual of bool|Proximity of …`),
│                              #   `LayerSettings.Streaming` replacing `Loaded`; runtime `Wanted` +
│                              #   `ProximityDwellSeconds` fields on `EnvironmentLayer`; defaults
├── EnvironmentAsset.fs        # Environment asset metadata gains `LocalBounds : Gltf.Bounds option`
├── Assets.fs                  # Environment scan computes bounds metadata; invalid bounds records a
│                              #   Failed asset with the reason; props carry no proximity bounds
├── EnvironmentLayer.fs        # Pure helpers: validateProximity, initialWanted, worldBounds,
│                              #   distanceSquaredToBounds, stepProximity; stateLabel/unloadedCount/
│                              #   zoneStatus use runtime wanted and mode labels
├── Zone.fs                    # `updateStreaming` (per-frame proximity + dwell, bump LayersRevision on
│                              #   wanted flip); replace Settings.Loaded checks with Wanted; initialize/
│                              #   reset runtime fields on install/occupy/replace/reset; setLayerSettings
│                              #   updates wanted + validation side effects
├── ZoneTemplate.fs            # (unchanged shape) LayerTemplate.Settings carries Streaming
├── ScenarioZone.fs            # (unchanged) staging capture carries Settings, drops runtime fields
├── Project.fs                 # DTO streaming variant + proximity DTO; projectVersion = 3; no Loaded
state/
├── GameplayState.fs           # `updateLayerStreaming` (active zone + player context, calls Zone.updateStreaming);
│                              #   request/pin/add/staging/replace use Wanted; evaluate incoming zone before
│                              #   request in swapZone; staging uses initialWanted
├── Command.fs                 # (unchanged) LayerSettingsSet carries Before/After LayerSettings
├── Undo.fs                    # stale part-selection drop uses Wanted
editor/
├── Inspector.fs               # Streaming mode combo (Manual/Proximity); Manual Loaded checkbox;
│                              #   Proximity distance/dwell drag fields; environment suffix count
├── Selection.fs               # setLayerSettings validates proximity + commits one step; part-edit gates
│                              #   and stale selection use Wanted
├── Outliner.fs                # state labels via stateLabel; part rows disabled when not Wanted
├── Spawning.fs                # duplicate gate uses Wanted
mcp/
└── Tools.fs                   # layer JSON gains streaming/loaded(runtime)/proximity; part-edit refusal parity
screen/
└── GameplayScreen.fs          # call GameplayState.updateLayerStreaming before refreshPinned/pump/reconcile
test/
├── GltfTests.fs               # loadBounds transforms/instancing/unreferenced/invalid tests
├── EnvironmentLayerTests.fs   # mode validation/defaults, world AABB, distance, hysteresis/dwell, labels/status
├── GameplayStateTests.fs      # update pass, request/pin/unload/dwell/shared/budget/edit/no-player/alloc tests
├── ZoneTests.fs               # streaming settings revision/sync, install/reset runtime normalization
├── SelectionTests.fs          # mode switch undo/redo, Manual gate, proximity validation, stale selections
├── ProjectTests.fs            # v3 streaming round-trip, scenario contents, invalid proximity, legacy removal
├── ScenarioTests.fs / ScenarioForkTests.fs # capture/fork/restage/reset/delete preserve Streaming
├── EnvironmentBatchTests.fs / ViewportTests.fs # unloaded proximity excluded/restored
├── McpTests.fs                # streaming JSON fields and part-edit refusal parity
└── TestSupport.fs / EntityTests.fs # fixture fields LocalBounds/Wanted/defaults
```

**Structure Decision**: Keep the existing flat domain-cluster layout and one-directional compile
order. No new module is introduced: `core/Gltf.fs` owns the JSON-only scene bounds reader,
`world/Entity.fs` owns the settings and runtime value shapes, `world/EnvironmentAsset.fs` and
`world/Assets.fs` own source bounds metadata, `world/EnvironmentLayer.fs` keeps pure layer/proximity
math and readout rules, `world/Zone.fs` owns the per-frame streaming loop and live lifecycle, and
`state/GameplayState.fs` owns active-zone/player orchestration and pin/request coordination. Editor
surfaces stay in `editor/`, serialization in `world/Project.fs`, and the screen update hook in
`screen/GameplayScreen.fs`.

## Complexity Tracking

No Constitution Check violations to justify.

## Phase 0: Outline & Research

All unknowns are resolved in [research.md](./research.md):

- D1: Streaming mode type shape, defaults, validation and mode-switch semantics (`Loaded` removed).
- D2: Source geometry AABB metadata, JSON-only scan, world bounds transform and failure handling.
- D3: Runtime wanted/dwell state on `EnvironmentLayer` and the active-zone per-frame update.
- D4: Replacing every `Settings.Loaded` decision with runtime `Wanted` across request/pin/reconcile.
- D5: Proximity math (3D point-to-AABB, hysteresis, dwell) and readout/status labels.
- D6: Editor/MCP controls, validation, selection gates, undo/redo and mode switching.
- D7: Staging/scenario/zone capture and Project DTO v3 (no legacy).
- D8: Headless test seams, allocation checks and explicit scope boundaries.

## Phase 1: Design & Contracts

- [data-model.md](./data-model.md) — `LayerProximity`, `LayerStreaming`, `LayerSettings`, runtime fields,
  bounds metadata, DTO v3, invariants, state transitions and residency model.
- [contracts/layer-model.md](./contracts/layer-model.md) — mode semantics/defaults/validation, AABB
  metadata requirement, world bounds/distance/proximity truth table, readout labels and status.
- [contracts/residency-streaming.md](./contracts/residency-streaming.md) — per-frame update order,
  wanted/pin/request/reconcile composition, hysteresis/dwell, lazy eviction, shared sources,
  over-budget rule, active-zone scope and failure reporting.
- [contracts/editor.md](./contracts/editor.md) — Inspector mode/fields, selection/edit gates,
  Outliner/MCP readouts, validation and undo/redo semantics.
- [contracts/staging-persistence.md](./contracts/staging-persistence.md) — staging capture/fork/restage/
  reset/delete preservation, runtime field exclusion, Project DTO v3 and no legacy migration.
- [quickstart.md](./quickstart.md) — runnable headless checks and manual editor validation mapped to
  US1–US4 and SC-001–SC-010.
