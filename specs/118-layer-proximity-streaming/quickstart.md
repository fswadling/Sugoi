# Quickstart: Layer proximity streaming validation

**Feature**: `118-layer-proximity-streaming` | **Date**: 2026-12-28

Run the headless checks first; they use the device-free `TestSupport` fixtures and require no window
or GPU. Manual editor checks then confirm the interactive surfaces.

## Prerequisites and commands

```bash
# From the repository root (Sugoi/)
DOTNET_ROLL_FORWARD=Major dotnet build Sugoi.fsproj
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --logger "console;verbosity=minimal"
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~EnvironmentLayer"
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~GameplayState"
```

Run the game for manual checks with `dotnet run --project Sugoi.fsproj` (supplied assets and
manifests live in `assets/environments/`). `project.manifest` is version 3; a pre-feature manifest in
the working directory is intentionally not read.

## Headless validation map

| Area | Test target | Proves |
| --- | --- | --- |
| Bounds metadata parsing | `test/GltfTests.fs` | FR-005, FR-006, SC-007 |
| Modes, defaults, validation, AABB/distance/step math, labels/status | `test/EnvironmentLayerTests.fs` | FR-001–FR-007, FR-014, SC-001, SC-003, SC-007, SC-010 |
| Per-frame streaming, request/pin/reconcile, budget/share/edit fallback, zero alloc | `test/GameplayStateTests.fs`, `test/ZoneTests.fs` | US2, US3, FR-004, FR-007–FR-013, FR-016, SC-002–SC-005, SC-008–SC-009 |
| Inspector/MCP/selection gates, mode switching, undo/redo | `test/SelectionTests.fs`, `test/McpTests.fs` | US1, US3, FR-002, FR-014, SC-001, SC-010 |
| Staging/scenario/fork/restage/persistence | `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/ProjectTests.fs` | US4, FR-015, SC-006 |
| Unloaded layer exclusion/restoration | `test/EnvironmentBatchTests.fs`, `test/ViewportTests.fs` | FR-009, FR-010, SC-004 |

## Headless scenarios

### US1 — Choose a layer's streaming mode (FR-001–FR-003, SC-001)

1. Create a layer with `defaultLayerSettings`; assert `Streaming = Manual true` and
   `Wanted = true`.
2. Switch it through `Manual false`, `Proximity` via `Selection.setLayerSettings`; assert
   each change is one undo step and undo/redo restores the exact prior `LayerSettings`.
3. Switch from `Proximity` to `Manual` and assert it defaults to `Manual true` (not current runtime
   residency); switch to `Proximity` and assert `defaultLayerProximity` values.
4. Submit negative, NaN, and `UnloadDistance < LoadDistance` proximity settings; assert refusal with
   diagnostic, settings unchanged, undo depth unchanged.

### US2 — Stream layers as the player explores (FR-004–FR-010, SC-002–SC-004)

1. Build a zone with three Proximity layers at distinct world bounds and a bound player actor
   positioned outside all load margins; run `GameplayState.updateLayerStreaming` +
   `reconcileZoneLayers`: assert no requests, labels `Unloaded (proximity)`, no geometry/collision/
   pick/part stats, zone status Ready.
2. Move the player within a layer's `LoadDistance`; run update/reconcile: assert an async request is
   issued and, when the source is installed, geometry/collision/picking appear exactly once with no
   frame wait.
3. Move the player outside `UnloadDistance` but within `DwellSeconds`: assert still wanted; advance
   time past dwell and assert the layer detaches on the next reconcile and its source is unpinned
   but remains cached under budget. Re-enter and assert restore in one rendered frame without a new
   storage request; evict the source while unloaded and re-enter to assert asynchronous restore.
4. Oscillate the player across the load/unload boundaries inside the band for 20 evaluations: assert
   zero load/unload churn; verify dwell timer resets on re-entry.
5. Position the player outside then move into the AABB: assert distance zero / always wanted;
   repeat with a vertically separated AABB to confirm 3D distance.

### US3 — Preserve manual behaviour and residency (FR-011–FR-013, FR-017, SC-005, SC-009)

1. Place a Manual-loaded layer anywhere relative to the player; assert it stays wanted/resident through
   update/reconcile.
2. Manual false layer: assert no request/pin/geometry/collision/pick and label
   `Unloaded (disabled)`; Manual true behaves like 117. Hidden loaded layer stays resident and
   immediately showable; visibility/collision changes do not alter wanted.
3. Share one source between Manual/wanted Proximity layers; move the proximity layer out of
   range: assert the shared source stays resident/protected and other layers unchanged. Move all
   wanted users away: source unpinned and eligible for eviction; force over-budget eviction and
   confirm it is reclaimed.
4. Clear the player: run update for Proximity layers; assert they become unwanted/unloaded in both
   editing and play. With a bound player, assert edit and play produce the same wanted state and
   toggling `state.Editing` never mutates it.
5. Create an inactive zone with Proximity layers; assert zero requests/pins/streaming while another
   zone is active; switch to it and assert streaming evaluates immediately.
6. Add wanted layers over `EnvironmentBudgetBytes`; assert all remain protected (no cap/rank).
7. Give a Proximity layer an unknown source or one whose bounds metadata failed; assert update marks
   it wanted and reconcile reports `Failed`/unknown source when wanted, with no request; Manual
   unloaded stays silent until wanted.

### US4 — Authoring and persistence (FR-015, SC-006)

1. Capture staging from a zone with 17 layers spanning all modes and non-default proximity values;
   encode/decode via `Project`; assert exact round-trip and project version 3.
2. Fork/restage into absent/present zones; assert modes/values preserved once, no duplicate layers,
   runtime wanted/dwell not serialized.
3. Reset an editable Proximity layer to source; assert streaming mode/settings preserved; undo/redo
   restores arrangement/settings.
4. Delete a zone with mixed-mode layers and undo; assert layers return with modes/settings intact.
5. Decode a project/scenario with invalid proximity values; assert it fails loudly through the
   existing decode error path.

### SC-008 — No allocations in steady state

Warm up a 17-layer mixed-mode zone; assert `GameplayState.updateLayerStreaming`,
`GameplayState.refreshPinned` (unchanged revision), and `Zone.reconcileLayers` each allocate zero
bytes over 600 frames with unchanged wanted membership; move one layer across load margin and verify
a single wanted flip bumps `LayersRevision` once.

## Manual editor checks

1. Launch the game and select a layer; confirm the `Streaming` combo shows `Manual` and the `Loaded`
   checkbox. Switch to `Proximity`: confirm `Load distance`, `Unload distance`, `Dwell seconds`
   appear with defaults and `Loaded` disappears; switch back to `Manual`: confirm the Loaded checkbox
   returns with loaded enabled.
2. Enter an invalid proximity value (unload < load or negative): confirm the edit is refused with a
   diagnostic and the previous values remain.
3. Save/reopen, capture/fork/restage and undo/redo mode switches and proximity edits; confirm exact
   values persist.
4. In play with a bound player, walk toward a Proximity room: confirm it begins loading near its
   bounds, appears once ready, and leaves its label as `Unloaded (proximity)` when left outside the
   unload margin past dwell; confirm geometry, collision and viewport picking disappear while unloaded
   and re-enter restores promptly.
5. Switch to edit mode: confirm all Proximity layers are loaded/visible/editable; confirm Manual
   disabled still reads `Unloaded (disabled)` and its part rows are disabled.
6. Open the Outliner: confirm labels distinguish `Unloaded (disabled)` from `Unloaded (proximity)`,
   and `Environment:` count reflects non-wanted layers.
