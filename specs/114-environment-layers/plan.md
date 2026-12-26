# Implementation Plan: Environment layers

**Branch**: `114-environment-layers` | **Date**: 2026-12-26 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `specs/114-environment-layers/spec.md`

## Summary

Replace a zone's single environment slot with an ordered, dynamically sized collection of named
**environment layers**. Each layer is one placement of an environment asset with its own
transform, visibility/collision/lock settings, link-or-editable part arrangement and independent
part slot map; standalone zone props remain a separate, unchanged category with their own capacity.
Every part operation resolves the owning layer through its part epoch, so duplicate names and
repeated assets cannot cross-target. Layers compose their placement around the asset origin
consistently across rendering, camera culling, picking and enabled collision, and participate in
zone-aware undo/redo. Linked layers materialize their parts from the shared environment asset on
load and persist only their link and settings; an explicit conversion freezes the current
arrangement as editable, and an editable layer whose saved part lookup no longer resolves is
reported incompatible without losing its edits until an explicit, undoable reset to source.
All layer sources referenced by the active zone are requested asynchronously and pinned as a set
(shared assets load once and stay protected across direct zone switches); removal, replacement,
zone deletion and world clear reassess references before unloading, and eviction recovery
deactivates then restores layer resources without stale geometry. The editor gains layer add
(from the Asset Browser), nested layer/part inspection in the Outliner, a layer Inspector
(name, placement, settings, link, reset, remove), hidden-layer picking exclusion, and aggregate
per-zone environment status (`Failed` with zone/layer/source/reason diagnostics, `Ready`,
`Loading`, `Unloaded`) that never gates zone transitions, simulation or cues.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing dependencies only — `SDL3-CS` (SDL_gpu), `JoltPhysicsSharp`,
`Prime` symbolic-expression converter, existing ImGui bindings, existing xUnit 2.9.2 test stack.
No new NuGet packages, shaders or native code.

**Storage**: `project.manifest` (s-syntax via Prime). Scenario staging gains a layer array; the
project format version moves from 1 to 2, with version-1 decode migrating a stored single
environment to one editable layer and an empty zone to zero layers. No runtime/player save state.

**Testing**: Headless xUnit tests over device-free `TestSupport` fixtures (zero/undefined device
handles) plus allocation assertions via `TestSupport.assertAllocatesNothing`; manual visual and
editor validation in [quickstart.md](./quickstart.md).

**Target Platform**: Desktop Windows/Linux/macOS via SDL3 GPU (existing build); headless checks
require no GPU.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: After loading and initial sizing, traversing the layer collection on the
frame path (culling, batching, reconciliation, pinning) allocates no managed memory while layer
membership is unchanged; moving/hiding a layer updates the next rendered frame. Shared active
sources have zero evictions and zero repeat loads across direct room switches.

**Constraints**: No predefined layer count limit; each layer keeps an independent part capacity
(default 512 slots, sized larger only when a materialized source needs it) with overruns reported
before any partial change; positive uniform layer scale only; engine part lookup checks are the
compatibility test (manifest versioning, reordered-but-passing geometry, automatic remapping and
file monitoring are out of scope). Residency budget (2 GB) and async loading are unchanged;
pinned active sources are retained even over budget and become evictable when protection ends.
Aggregate environment status is report-only: no zone-transition waits, failure halts, preload cues
or transition effects.

**Scale/Scope**: Supplied Classroom (349 parts) and School Grounds (341 parts) must coexist in one
zone; controlled short-scale fixture uses 17 small layers from distinct sources (SC-006). Layer
collection grows dynamically; per-layer part maps match the existing fixed-capacity slot-map
model. Standalone prop capacity stays `Zone.PropsCapacity = 32`.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Reuses the existing `Zone`/`Environment`/`Prop`/`EnvironmentBatch`/`Assets`/`ZoneStaging`/`Project` pipeline. Adds one small pure module (`world/EnvironmentLayer.fs`) and replaces the single-environment field with a layer array; no new subsystem, render pass, shader, asset kind or dependency. |
| II. Fail Loudly | PASS | Invalid layer placement (non-uniform/non-positive/non-finite scale) and per-layer part-capacity overruns are reported and refused before mutation; missing part lookups in an editable layer become an explicit `Incompatible` state with a reason, never a silent fallback; direct invalid requests raise as today. Expected load failures remain values (`Failed`). |
| III. Spec-First | PASS | Derived from `specs/114-environment-layers/spec.md` and its five 2026-12-26 clarifications; decisions recorded in [research.md](./research.md), [data-model.md](./data-model.md) and [contracts/](./contracts/). |
| IV. Data-Oriented Architecture | PASS | `[<Struct>]` layer/settings/transform/status values; a compact growable layer array on the zone traversed by index; each layer owns a contiguous `SlotMap<Prop>`; per-layer retained visibility snapshots are flat `bool` arrays in the zone batch; no inheritance or per-part heap wrappers. |
| V. Minimise GC Pressure | PASS | Layer traversal in gather/reconcile/pinning is indexed loops over arrays/spans with no LINQ, closures or temporary lists; pinning rebuilds only when zone/layer membership changes; retained snapshots grow only on layer add/capacity discovery; the steady-state layer traversal allocates zero bytes (asserted headlessly). |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds only struct values, per-layer slot maps and
one-time snapshot growth; no gate violation appears after the contracts and data model are fixed.

## Project Structure

### Documentation (this feature)

```text
specs/114-environment-layers/
├── spec.md                  # Feature specification (clarified)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions (D1–D9)
├── data-model.md            # Phase 1 entities, fields, invariants and state transitions
├── contracts/
│   ├── layer-model.md       # Layer identity, settings, placement math, capacity and validation
│   ├── rendering-physics.md # Multi-layer batching/culling, collision, picking and zero-allocation traversal
│   ├── residency-status.md  # Multi-source pinning, async load/evict/return, layer states and aggregate status
│   ├── editor.md            # Asset Browser, Outliner, Inspector, Viewport, commands, lock/editable gates, MCP
│   └── staging-persistence.md # Scenario capture/fork/restage, zone contents, project v2 and v1 migration
├── quickstart.md            # Headless and manual validation for US1–US3 and SC-001–SC-007
├── checklists/
│   └── requirements.md      # Spec quality checklist (16/16)
└── tasks.md                 # Phase 2 output (/speckit-tasks — NOT created here)
```

### Source Code (repository root)

```text
world/
├── Entity.fs                 # Replace single `Environment`/`PartsSource` with `EnvironmentLayer`,
│                             #   `LayerSettings`, `LayerLink`, `LayerState`; part refs scoped by layer `PartEpoch`
├── EnvironmentLayer.fs       # NEW (after Entity.fs, before EnvironmentBatch.fs): pure layer helpers —
│                             #   placement validation/composition, part-lookup validation, status aggregation
├── EnvironmentAsset.fs       # Add a part-range lookup helper used by renderer/collider/incompatibility validation
├── EnvironmentRender.fs      # (unchanged shape) per-part renderer still owns asset/submesh range/bounds
├── EnvironmentBatch.fs       # Multi-layer gather: layer placement in world matrices/culling, per-layer
│                             #   visibility snapshots, hidden-layer exclusion, visible-layer part statistics
├── Assets.fs                 # Failure-reason accessor; over-budget eviction when protection narrows/ends
├── ZoneTemplate.fs           # `LayerTemplate` and `ZoneStaging.Layers` replace the single environment template
├── Zone.fs                   # Growable compact layer array, layer lifecycle/placement/settings/link/reset,
│                             #   layer-aware parts/bodies/renderers/picking refs, capture/occupy, status
├── ScenarioZone.fs           # Capture staging layers in order (linked link-only, editable with parts)
├── Project.fs                # Version 2 DTOs with `LayerDto` array; version-1 single-environment migration
├── Cue.fs / Systems.fs       # (unchanged gameplay/cue behaviour; no layer gating of transitions/halts)
state/
├── Command.fs                # Layer add/remove/reset (state-level) and transform/rename/settings/link (zone-level)
├── GameplayState.fs          # Layer residency reassessment, pin-set refresh, active-zone layer reconcile,
│                             #   staging/zone-delete/replace/clear source reassessment
├── Undo.fs                   # State-level dispatch for layer add/remove/reset; stale selection cleanup hooks
├── ScenarioFork.fs           # Fits/capacity checks for layer staging; restage replaces whole layer set
├── EditorState.fs            # Transient `SelectedLayer` and layer name/placement editing fields (not persisted)
├── Selection.fs              # Layer/part gates (editable, unlocked), layer operations, stale selection dropping
editor/
├── AssetBrowser.fs           # Environment click adds a new layer to the active zone (one undo step)
├── Outliner.fs               # Zones with aggregate status markers; active zone `Layers` section with nested parts
├── Inspector.fs              # Layer subject: name, source/state, placement, settings, link/reset/remove;
│                             #   fallback environment summary shows aggregate status
├── Viewport.fs               # Skip hidden-layer markers; pick visible layers via bodies + geometry test,
│                             #   excluding hidden-layer bodies
├── Spawning.fs               # Part duplicate resolves owning layer; requires editable+unlocked and capacity
├── Editor.fs                 # Layer selection mutual exclusion; transforms/gizmo still target selected entity/part
mcp/
├── Tools.fs                  # Zone summary/detail layer arrays; parts collected across layers; duplicate capacity
screen/
├── GameplayScreen.fs         # Pin all distinct active-layer sources (cached); reconcile all active-zone layers;
│                             #   pass layers to static gather
Shell.fs                      # Debug readout totals active-zone layers/parts
Sugoi.fsproj                  # Register `world/EnvironmentLayer.fs` after `world/Entity.fs`
test/
├── TestSupport.fs            # Layer/environment fixtures replacing single-environment fixtures
├── EnvironmentLayerTests.fs  # NEW: placement validation/composition, part lookup validation, status aggregation
├── ZoneTests.fs              # Layer add/remove/order/identity, parts independence, capture/restore, link/reset
├── EnvironmentBatchTests.fs  # Multi-layer placement/culling/stats, hidden exclusion, zero-allocation traversal
├── AssetsTests.fs / AssetLoadTests.fs # Multi-source pinning, shared residency, eviction/return
├── GameplayStateTests.fs / ScenarioForkTests.fs / ScenarioTests.fs # Staging/fork/restage/delete restore/residency
├── ProjectTests.fs           # v2 round-trip and v1 legacy single-environment migration
├── SelectionTests.fs / SpawningTests.fs / ViewportTests.fs # Gates, duplicate capacity, hidden picking
├── McpTests.fs               # Layer-aware zone/entity/duplicate/set-environment responses
└── Sugoi.Tests.fsproj        # Register the new test module(s)
```

**Structure Decision**: Keep the existing flat domain-cluster layout and one-directional compile
order. The layer value types live beside the other entity kinds in `world/Entity.fs`;
`world/EnvironmentLayer.fs` holds pure, device-free helpers (placement math/validation, part
lookup validation, aggregate status) and is compiled after `Entity.fs` and before
`EnvironmentBatch.fs`/`ZoneTemplate.fs`/`Zone.fs`. `world/Zone.fs` remains the one owner of live
layer lifecycle and resolvers; `world/EnvironmentBatch.fs` remains the one owner of static
batching/culling and receives layers as a value span without naming `Zone`. State-level residency
reassessment stays in `state/GameplayState.fs`/`state/Undo.fs` where all present zones are
visible; `world/Assets.fs` remains the one owner of load queue, pins, cache eviction and loaded
asset residency. No new top-level directory, project, shader or native component is introduced.

## Complexity Tracking

No Constitution Check violations to justify.

## Phase 0: Outline & Research

All unknowns are resolved in [research.md](./research.md):

- D1: Live layer model, growable collection, identity/epoch allocation and per-layer part capacity.
- D2: Layer placement math, positive uniform scale validation and render/collision/culling/picking agreement.
- D3: Part ownership resolution, undo command shapes, lock/editable edit gates and stale selections.
- D4: Linked/editable materialization, conversion, incompatible-layer detection and reset-to-source undo.
- D5: Multi-layer batch gather, per-layer visibility snapshots, hidden-layer stats and zero-allocation traversal.
- D6: Multi-source pinning/requesting, shared asset residency, reference reassessment and eviction recovery.
- D7: Per-layer state machine, aggregate zone status rules and failure diagnostics.
- D8: Scenario staging, zone delete/restore, project format v2 and legacy v1 migration.
- D9: Editor surfaces, selection model, MCP compatibility, compile order and headless test seams.

## Phase 1: Design & Contracts

- [data-model.md](./data-model.md) — `EnvironmentLayer`, layer settings/link/state, layer templates and
  staging, zone/batch/pinning state, layer commands, status values, invariants and lifecycle tables.
- [contracts/layer-model.md](./contracts/layer-model.md) — identity/epoch rules, placement validation and
  composition, part ownership, per-layer capacity and refusal rules.
- [contracts/rendering-physics.md](./contracts/rendering-physics.md) — world-matrix agreement, multi-layer
  gather/statistics/reuse/zero-allocation, collision-body gating and hidden-layer picking.
- [contracts/residency-status.md](./contracts/residency-status.md) — active-zone pin set, async load,
  shared residency, release/reassess, eviction recovery, failure reporting and aggregate status.
- [contracts/editor.md](./contracts/editor.md) — Asset Browser add, Outliner nested layers/parts, Inspector
  layer subject, Viewport hidden exclusion, lock/editable gates, command/undo shapes and MCP updates.
- [contracts/staging-persistence.md](./contracts/staging-persistence.md) — scenario capture/fork/restage,
  zone delete/restore, project v2 DTOs and version-1 migration, no-duplicate staging rule.
- [quickstart.md](./quickstart.md) — runnable headless checks and manual scenarios for US1–US3 and
  SC-001–SC-007.
