# Quickstart: Environment layer unloading validation

**Feature**: `117-layer-unloading` | **Date**: 2026-12-27

Run the headless checks first; they use the device-free `TestSupport` fixtures and require no
window or GPU. Manual editor checks then confirm the interactive surfaces.

## Prerequisites and commands

```bash
# From the repository root (Sugoi/)
dotnet build
dotnet test test/Sugoi.Tests.fsproj
dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~EnvironmentLayer"
dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~GameplayState"
```

Run the game for manual checks with `dotnet run --project Sugoi.fsproj` (the supplied assets and
manifests are in `assets/environments/`).

## Headless validation map

| Area | Test target | Proves |
| --- | --- | --- |
| Setting, labels, status/count | `test/EnvironmentLayerTests.fs` | FR-001, FR-008, FR-009, SC-011, SC-012 |
| Residency, reconcile, pinning, lazy cache | `test/GameplayStateTests.fs`, `test/ZoneTests.fs` | US1, US2, FR-003–FR-006, FR-011–FR-014, SC-001, SC-002, SC-006–SC-010 |
| Editor gates, lock, undo, part selections | `test/SelectionTests.fs` | FR-002, FR-007, SC-005 |
| Batch/render exclusion and restore | `test/EnvironmentBatchTests.fs`, `test/ViewportTests.fs` | FR-003, SC-001 |
| Staging/fork/restage/persistence/migration | `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/ProjectTests.fs` | US3, FR-010, SC-004 |
| MCP parity | `test/McpTests.fs` | layer `loaded` field, part-edit refusal |

## Headless scenarios

### US1 — Park a layer as unloaded (FR-001–FR-007, SC-001, SC-003, SC-005, SC-010)

1. Build a zone with two resident layers (using `TestSupport` `room`/`twin` fixtures) and reconcile
   to `Active`; note part counts, placement, `BodyToEntity` entries and batch draws.
2. Set layer A's settings to `{ defaultLayerSettings with Loaded = false }` via
   `Selection.setLayerSettings` (or `Zone.setLayerSettings`), then run
   `Zone.reconcileLayers`/`GameplayState.reconcileZoneLayers` and batch gather:
   assert layer A's `State = Unloaded`, its parts retain count/placement, no part has `Physics`,
   `BodyToEntity` has no entries for A, batch part counts/instances exclude A, and layer B and all
   other entities are unchanged.
3. Assert layer A is still in `Zone.Layers` in order, selectable by layer id, and its layer details
   remain editable (rename, placement, Visible/Collision/Lock changes commit under lock rules and
   survive re-enable). Assert `Zone.unloadedLayerCount zone = 1` and
   `Zone.environmentStatus` is `EnvironmentReady` when loaded layers are ready.
4. Assert `Viewport.pick` and marker/culling reads skip layer A while unloaded; set `Loaded = true`
   again, reconcile, and assert geometry/collision and picking/markers return in one pass with no
   request issued (source still cached, `Assets.Pool` unchanged), exactly one copy of every part.
5. Repeat with an editable layer carrying local edits/deletions/duplicates: unload, force the
   source out of residency, re-enable, complete the load: assert the part arrangement is intact.
6. Lock the layer and attempt the toggle: assert refusal and no history step; unlock, toggle, undo
   and redo: assert `Loaded` and effects return.

### US2 — Separate unloaded from hidden and manage states (FR-006, FR-008, FR-009, FR-012, SC-002, SC-008, SC-009, SC-011, SC-012)

1. Hide a loaded, active layer: assert it stays `Active`/resident and `EnvironmentBatch` restores
   its parts immediately when shown again.
2. With the layer hidden, mark it unloaded: assert it is `Unloaded (disabled)`, not drawn/pickable
   or collidable (including markers and `Viewport.pick`); toggle Visible while unloaded and assert
   no load is requested and the visible setting is preserved for re-enable.
3. Put the source in `Loading`/queued state for a layer, mark it unloaded, complete the load, run
   reconcile: assert the layer stays `Unloaded` (no late geometry/body), repeat 10 times with zero
   late appearances; re-enable and assert it loads/attaches normally (SC-008).
4. Give an unloaded layer an unknown/missing source: assert no request and no diagnostic while
   unloaded; set `Loaded = true` and assert it becomes `Failed` with one diagnostic naming the
   layer/source/reason; mark a failed/incompatible layer unloaded and assert it returns to
   `Unloaded` until re-enabled.
5. With a part of an editable layer selected, mark the layer unloaded: assert the part selection is
   cleared, the layer selection may remain, and part edit calls are refused with a diagnostic.
6. Status truth table: loaded active + disabled → `Ready`; loaded loading + disabled → `Loading`;
   loaded failed + disabled → `Failed` (loaded only); all disabled → `Ready`; assert
   `unloadedCount` matches exactly in each combination.
7. Enter play with an unloaded layer present: assert no request/pin and no added wait/halt; over 600
   frames and 20 zone switches unloaded layers produce zero load requests; loaded layers behave as
   before (SC-002).

### US3 — Authoring and reuse (FR-010, SC-004)

1. Capture staging from a zone with 17 layers mixing loaded macro layers and unloaded interior
   layers; encode via `Project.encode`, decode, reopen: assert every layer's `Loaded` state and
   settings match exactly once.
2. Fork/restage the scenario into absent and present zones: assert loaded/unloaded states match
   once, no duplicates; unloaded layers are not requested and remain `Unloaded`.
3. Open legacy fixtures: a v2 layer-settings DTO missing `Loaded` decodes as loaded; a v1
   single-environment project decodes to one editable layer with `Loaded = true`; empty stays
   empty.
4. Reset a resident-source editable unloaded layer to source: assert settings (incl. `Loaded`) are
   preserved; undo restores the previous arrangement and keeps `Loaded = false`.
5. Delete a zone containing an unloaded layer and undo: assert the layer returns with `Loaded =
   false` and is not requested/pinned.

### Shared sources and lazy eviction (FR-004, FR-013, SC-007, SC-010)

1. Two layers (same or different zones) share a source; unload one: assert the other stays `Active`
   and the source remains pinned/resident through 20 zone switches, with zero evictions/reloads.
2. Unload the last loaded user of a source under budget: assert the source stays cached
   (`isEnvironmentResident = true`) and no request is made on re-enable.
3. Force `ResidentBytes` over `EnvironmentBudgetBytes` while the source is unpinned (referenced only
   by unloaded layers) and run `evictOverBudget`: assert it is evicted; re-enable then loads
   asynchronously and restores.

### SC-006 — No allocations in steady state

Extend the existing 17-layer reconcile allocation test with a mixture of loaded and unloaded layers;
warm up, then assert `assertAllocatesNothing` over frames of `Zone.reconcileLayers` (and
`GameplayState.refreshPinned` with unchanged revision) reports zero bytes, while toggling one layer
once takes effect and no unloaded layer produces a load request over the 600-frame loop.

## Manual editor checks

1. Launch the game; add an environment layer in the Asset Browser. In the Inspector layer subject,
   confirm `Loaded` appears beside `Visible`/`Collision` and is checked.
2. Uncheck `Loaded`: confirm the layer's geometry, collision and viewport selection disappear, the
   state reads `Unloaded (disabled)`, the layer stays listed in the Outliner and remains selectable,
   and the Inspector environment line shows `Environment: Ready (1 unloaded)` when the remaining
   layers are ready.
3. Re-check `Loaded`: confirm geometry/collision return promptly (cached source) with placement and
   settings intact; check a hidden layer's behavior (hidden stays resident and instantly showable).
4. Lock the layer and confirm the `Loaded` checkbox is disabled and refuses changes; unlock and
   confirm undo/redo of the toggle.
5. With an editable layer, select a part, then uncheck `Loaded`: confirm the part selection clears
   and part rows in the Outliner are disabled; re-check and confirm editing returns.
6. Save/reopen and fork/restage a scenario mixing loaded and unloaded layers; confirm states are
   preserved and no duplicate layers appear. Open an older project and confirm every layer is loaded
   and unchanged.
7. With a shared exterior referenced by two rooms (one layer unloaded), switch between rooms and
   confirm the loaded room never reloads or loses the shared exterior.
