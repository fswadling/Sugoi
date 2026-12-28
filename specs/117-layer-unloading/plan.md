# Implementation Plan: Environment layer unloading

**Branch**: `117-layer-unloading` | **Date**: 2026-12-27 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `specs/117-layer-unloading/spec.md`

## Summary

Add an authored `Loaded` setting to every environment layer so a designer can park a layer as
intentionally unloaded: no source request, no pin, no geometry, collision, picking or rendering/
culling part statistics (the authored parts list stays inspectable), while it stays in the zone with
identity, order, name, placement, settings and authored parts intact. The change reuses the lifecycle already exercised by asset eviction: an unloaded
layer is torn down to `LayerState.Unloaded` (bodies destroyed, attachments cleared, batch reset) and
skipped by request/pin/status orchestration; re-enabling restores it from the shared cache within
the next rendered frame when the source is still resident, otherwise asynchronously. Unloading is
lazy: the source is merely unpinned so the existing budget eviction can reclaim it, keeping a
re-enable snappy while under budget. Shared sources stay protected while any loaded layer needs
them. The toggle is one undoable step in the Inspector, refused while the layer is locked; the
per-layer readout distinguishes `Unloaded (disabled)` from transient `Unloaded`; the zone-level
environment readout reports loaded-layer status plus an unloaded-layer count; the setting persists
through staging, scenario capture, fork, restage and layer reset, with existing projects defaulting
to loaded. Automatic activation (triggers, cues, proximity, prefetch, transitions) is out of scope.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing dependencies only — `Prime` symbolic-expression converter and
the existing xUnit test stack. No new NuGet packages, modules, shaders or native code; the
`Sugoi.fsproj` compile order is unchanged.

**Storage**: `project.manifest` s-syntax via Prime. `LayerSettingsDto` gains
`Loaded : bool option`; encode writes `Some s.Loaded`, decode uses `defaultArg s.Loaded true`.
Prime's missing-field behaviour was probed: a missing `bool` decodes as `false` while a missing
option decodes as `None`, so the option is required for a default-true setting. No project format
version bump (optional-field precedent from spec 112). `LayerTemplate.Settings` already carries the
flag through scenario staging; no structural staging change.

**Testing**: Headless xUnit over existing device-free `TestSupport` fixtures (`room`/`twin` assets,
`sharedState`, `newState`, `installLinked`, `assertAllocatesNothing`), plus manual editor checks in
[quickstart.md](./quickstart.md).

**Target Platform**: Desktop Windows/Linux/macOS via SDL3 GPU (existing build); headless tests
require no GPU.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: The toggle transitions once; steady-state per-frame reconciliation, pinning,
batching and culling with unloaded layers allocate no managed memory; unloaded layers produce zero
load requests across 600 frames and 20 zone switches (SC-002, SC-006); re-loading from cache
restores geometry and collision within one rendered frame (SC-010).

**Constraints**: Authored/manual control only — no trigger, cue, proximity, prefetch or transition
waits. Unloading never eagerly frees a cached source that fits the 2 GB budget; existing async
loading, pin protection, eviction and camera culling are unchanged. Locked layers refuse the toggle.
Source failures/incompatibility report only for loaded layers. No new `LayerState` variant, no
blocking load waits, existing visibility/collision semantics (including hidden layers remaining
loaded and collidable) unchanged. Per-layer parts remain in memory while unloaded as authored data
while GPU/RAM resources free with the source.

**Scale/Scope**: Any number of layers in any present zone; the same 17-layer fixture as spec 114
mixes loaded and unloaded layers. Standalone props, actors, waypoints, triggers, light and sky are
unaffected.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | One boolean on `[<Struct>] LayerSettings`, an unloaded-layer early branch in existing `Zone.reconcileLayerAt`, filtering at existing request/pin/status sites, one optional DTO field and two small pure helpers (`stateLabel`, `unloadedCount`). No new module, subsystem, dependency or compile-order entry; teardown/rematerialisation is the existing eviction path. |
| II. Fail Loudly | PASS | Locked toggle is refused with a diagnostic; invalid states remain explicit (`Failed`/`Incompatible`); failures report when a layer is loaded (documented deferred validation, not a silent fallback); direct invalid misuse keeps existing behaviour. A `bool` setting needs no extra validation. |
| III. Spec-First | PASS | Derived from `specs/117-layer-unloading/spec.md` and its five 2026-12-27 clarifications; decisions recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `LayerSettings` stays a struct record (one more bool); the layer array and per-layer `SlotMap<Prop>` are unchanged; helpers are indexed loops over the layer array with no new heap types per layer or frame. |
| V. Minimise GC Pressure | PASS | The unloaded steady state is a bool read plus an early-out; request/pin filtering runs inside existing loops; no new per-frame allocations. Existing allocation test is extended to a mixed loaded/unloaded 17-layer zone. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds only a struct field, an optional DTO field and
pure helpers; no gate violation appears after the data model and contracts are fixed.

## Project Structure

### Documentation (this feature)

```text
specs/117-layer-unloading/
├── spec.md                  # Feature specification (clarified)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D7)
├── data-model.md            # Phase 1 entities, DTOs, invariants and state transitions
├── contracts/
│   ├── layer-model.md       # Loaded setting, unloaded-layer invariants, readout labels, status/count helpers
│   ├── residency-status.md  # Request/pin filtering, reconcile transitions, lazy eviction, status rules
│   ├── editor.md            # Inspector toggle, lock gate, selection/edit gates, readouts, undo
│   └── staging-persistence.md # Staging capture/fork/restage/reset, project DTO migration
├── quickstart.md            # Headless and manual validation for US1–US3 and SC-001–SC-012
├── checklists/
│   └── requirements.md      # Spec quality checklist (17/17)
└── tasks.md                 # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
world/
├── Entity.fs                 # Add `Loaded : bool` to `LayerSettings`; default true in `defaultLayerSettings`
├── EnvironmentLayer.fs       # `stateLabel` (Unloaded (disabled) vs Unloaded/Resident/Loading/Failed/Incompatible);
│                             #   `zoneStatus` skips not-Loaded layers; new pure `unloadedCount`
├── Zone.fs                   # `reconcileLayerAt` unloaded-layer branch (teardown, clear state, no request);
│                             #   `setLayerSettings` bumps `LayersRevision` when Loaded changes;
│                             #   gate requests in `installLayerWith`/`occupyZoneWith`/`replaceLayerWith`;
│                             #   `unloadedLayerCount` helper
├── ZoneTemplate.fs           # (unchanged shape) `LayerTemplate.Settings` carries Loaded
├── ScenarioZone.fs           # (unchanged shape) staging capture copies Settings
├── Project.fs                # `LayerSettingsDto.Loaded : bool option`; encode `Some`, decode `defaultArg true`
state/
├── GameplayState.fs          # Filter request/pin on `Settings.Loaded`: `requestZoneLayers`,
│                             #   `refreshPinned`, `addLayerInternal`, `applyStaging`, `replaceZones`
├── Command.fs                # (unchanged) `LayerSettingsSet` already carries whole Before/After settings
├── Undo.fs                   # `dropStaleSelections` also drops a part selection whose owning layer is unloaded
editor/
├── Selection.fs              # Unlock exception includes Loaded; `partEditAllowed`/`Quiet` refuse unloaded layers;
│                             #   `dropStalePartSelection` drops a part selection whose layer is unloaded
├── Inspector.fs              # `Loaded` checkbox beside Visible/Collision inside the Locked gate; shared state
│                             #   label; `drawEnvironment` appends ` (N unloaded)` when N > 0
├── Outliner.fs               # Use shared state label; disable part rows for an unloaded layer
mcp/
├── Tools.fs                  # Layer JSON gains `loaded`; part-edit refusal mirrors the unloaded-layer gate
screen/
├── GameplayScreen.fs         # (unchanged) existing per-frame refreshPinned → pump → reconcileLayers drives the toggle
test/
├── EnvironmentLayerTests.fs  # Status ignores disabled layers; unloadedCount; stateLabel truth table
├── GameplayStateTests.fs     # Unload teardown/no request/no pin/cached reload/late load/shared source/unknown-source silence/staging/switch/600f-zero-request
├── SelectionTests.fs         # Locked/unlocked toggle, undo/redo, part selection drop, part-edit refusal, layer-level edit while unloaded
├── ProjectTests.fs           # 17-layer mixed Loaded round-trip; legacy layer settings missing Loaded decode as loaded
├── ScenarioTests.fs / ScenarioForkTests.fs / ZoneTests.fs # Capture/fork/restage/delete/undo preserve loaded
├── EnvironmentBatchTests.fs / ViewportTests.fs # Unloaded layer excluded from counts/draws/picking/markers; re-enable restores
└── McpTests.fs               # `loaded` field and part-edit refusal parity
```

**Structure Decision**: Keep the existing flat domain-cluster layout and one-directional compile
order. No new module is introduced: `world/Entity.fs` owns the value type, `world/EnvironmentLayer.fs`
keeps the pure layer helpers, `world/Zone.fs` owns live lifecycle/reconciliation, and
`state/GameplayState.fs` owns the pin/request orchestration where all present zones are visible.
`world/Assets.fs` and `world/AssetLoad.fs` are untouched — unloading only narrows the pin set and
stops requests; lazy cache eviction continues to work as built. The editor surfaces stay in
`editor/`; serialization stays in `world/Project.fs`.

## Complexity Tracking

No Constitution Check violations to justify.

## Phase 0: Outline & Research

All unknowns are resolved in [research.md](./research.md):

- D1: Authored `Loaded` setting representation, default and unloaded resting state (no new `LayerState`).
- D2: Reconciliation unloaded-layer branch, re-enable path and loading/late-load suppression.
- D3: Residency orchestration — request/pin filtering, revision bumping, lazy release and shared sources.
- D4: Editor selection/edit gates, lock behaviour and stale part-selection cleanup.
- D5: Per-layer and zone-level readouts, status rules and the unloaded count.
- D6: Staging/persistence, DTO option and legacy default (Prime missing-field behaviour).
- D7: Headless test seams, allocation checks and scope boundaries.

## Phase 1: Design & Contracts

- [data-model.md](./data-model.md) — `LayerSettings.Loaded`, `EnvironmentLayer` unloaded-layer invariants,
  `LayerSettingsDto`, state transitions, command/undo shape and status readout model.
- [contracts/layer-model.md](./contracts/layer-model.md) — setting semantics, default, unloaded-layer
  invariants, readout label rules and `zoneStatus`/`unloadedCount` truth tables.
- [contracts/residency-status.md](./contracts/residency-status.md) — pin/request composition,
  reconcile transitions, lazy eviction, shared-source safety, failure deferral and status rules.
- [contracts/editor.md](./contracts/editor.md) — Inspector toggle and lock gate, Selection gates and
  stale-selection cleanup, Outliner/MCP readouts, undo/redo semantics.
- [contracts/staging-persistence.md](./contracts/staging-persistence.md) — scenario capture/fork/
  restage/reset preservation, project DTO option and migration default.
- [quickstart.md](./quickstart.md) — runnable headless checks and manual editor validation mapped to
  US1–US3 and SC-001–SC-012.
