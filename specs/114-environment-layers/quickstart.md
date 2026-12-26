# Quickstart: Environment layers validation

**Feature**: `114-environment-layers` | **Date**: 2026-12-26

Run the headless checks first; they use the device-free `TestSupport` fixtures and require no
window/GPU. Manual editor checks then confirm the interactive surfaces.

## Prerequisites and commands

```bash
# From the repository root (Sugoi/)
dotnet build
dotnet test test/Sugoi.Tests.fsproj
dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~EnvironmentLayer"
```

Run the game for the manual scenarios with `dotnet run --project Sugoi.fsproj` (the supplied
Classroom and School Grounds assets/manifests are in `assets/environments/`).

## Headless validation map

| Area | Suggested test target | Proves |
|---|---|---|
| Layer model/placement/capacity | `test/EnvironmentLayerTests.fs`, `test/ZoneTests.fs` | US1, US3, FR-001–FR-007, FR-013, FR-014 |
| Multi-layer render/cull/collision/picking | `test/EnvironmentBatchTests.fs`, `test/ViewportTests.fs` | US1, FR-003, FR-004, FR-009 |
| Residency/status/eviction | `test/AssetsTests.fs`, `test/AssetLoadTests.fs`, `test/GameplayStateTests.fs` | US1, US2, FR-010–FR-012, FR-015 |
| Staging/fork/persistence | `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/ProjectTests.fs` | US2, US3, FR-008, SC-003, SC-005 |
| Editor gates/selection/duplicate | `test/SelectionTests.fs`, `test/SpawningTests.fs` | US1, US3, FR-004–FR-007 |
| MCP | `test/McpTests.fs` | layer-aware server compatibility |

## Headless scenarios

### US1 — Classroom + School Grounds (FR-001–FR-004, SC-001)

1. Build a headless zone with Classroom as an editable layer (349 parts), a placed prop, an
   actor and a chosen sky; install School Grounds as a second linked layer (341 parts, resident
   fixture).
2. Assert both layers exist in order, each part count matches (349 + 341), standalone prop
   count is unchanged, and every part ref resolves only to its owning layer (including with
   duplicate part names).
3. Move, rotate and uniformly scale the grounds layer; assert only its part world matrices,
   culling boxes and bodies move; desks/prop/actor/light/sky and the classroom layer are
   unchanged.
4. Disable the grounds layer's collision and assert it has no bodies (`BodyToEntity` has no
   entries for its parts) while it still renders/counts; re-enable and assert bodies return.
5. Hide the grounds layer: assert its parts drop out of `PartEligible/Retained/Culled`, draws,
   markers and pick results; assert its collision setting/body state is preserved.
6. Lock the grounds layer: assert rename/placement/settings/part-edit/duplicate/delete/remove
   are refused and leave data unchanged; unlock succeeds.
7. Remove each layer and undo/redo: assert only that layer and its own parts leave/return with
   its settings and part identities; unrelated props/actors/layers stay.

### US2 — Shared scenery across rooms (FR-010–FR-012, SC-002, SC-004)

1. Create two zones sharing the same exterior asset id with different layer placements. Load
   once; assert one manager residency entry and two layer part sets.
2. Alternate zones 20 times with the shared exterior loaded; assert the shared asset id stays in
   the pin set, is never evicted and is never reloaded; each zone keeps its own layer placement.
3. Delete an inactive zone sharing the asset; assert the asset remains resident for the other
   zone. Delete/remove the last referencing layer; assert `releaseEnvironment` is called and the
   source becomes LRU-evictable.
4. Force an offscreen source eviction, then return: assert the layer deactivates before reload
   (no stale draw/body), requests asynchronously, then restores parts/placement/collision after
   load with no duplicates.
5. Make one layer's source load fail: assert its state is `Failed`, placement/settings survive
   save/reopen, other layers are usable, and one diagnostic names zone/layer/source/reason.

### US3 — Local edits, scenarios and compatibility (FR-005–FR-008, FR-013, SC-003, SC-005)

1. Place two copies of one environment asset. Make one editable and move/delete/duplicate parts;
   assert the other layer is unchanged and undo restores the intended part in the edited layer.
2. Convert a linked layer to editable (retaining its parts), then undo: assert linkage returns;
   redo restores the editable arrangement.
3. Capture staging, fork into an absent and a present zone: assert layers match exactly once
   (order, name, source, settings, link, editable part edits/deletions/duplicates) and forking
   again with identical staging creates no duplicate layers.
4. Save/reopen/fork: assert all layer settings and editable edits match; a linked layer
   reflects a newly added source building on the next load at each zone's own placement.
5. Open a version-1 project with an empty zone and one with a single environment: assert zero
   layers and one editable layer respectively, preserving parts/appearance/prop count.
6. Give an editable layer a part whose submesh lookup is absent from a resident source: assert
   `Incompatible`, no render/collision for that layer, edits preserved, other layers usable, and
   one diagnostic. Reset to Source: assert the source layout is installed at the same placement
   and settings, old part refs no longer resolve, and undo restores the incompatible edits.

### SC-006 — Dynamic layers and zero-allocation traversal

1. Install 17 small layers from distinct resident test assets; reconcile them and assert all 17
   become `Active` without manual retries.
2. Remove the middle layer and add another; assert the 16 surviving layers keep their ids,
   epochs, part refs and edits/selection resolution.
3. Warm up the batch (one dirty gather), then run 600 camera frames with unchanged layer
   membership and assert `TestSupport.assertAllocatesNothing` observes zero bytes from layer
   traversal/gather, while moving layers still marks dirty and updates the next frame.

### SC-007 — Aggregate status truth table (FR-015)

For a zone with layers in controlled states, assert `Zone.environmentStatus zoneName zone`
(internal `Active` displays as "Resident"):
- no layers → `EnvironmentReady`;
- all `Active` (including hidden/collision-disabled) → `EnvironmentReady`;
- one ready + one loading, in either completion order → `EnvironmentLoading`, then
  `EnvironmentReady`;
- one failed + one loading → `EnvironmentFailed` with the diagnostic (zone/layer/source/reason);
  remove the failed layer → `EnvironmentLoading`; remove the last → `EnvironmentReady`;
- active + `Unloaded` (no loading) → `EnvironmentUnloaded`.
Assert zone switches, a running cue and simulation do not wait/halt based on these states.

## Manual editor checks

1. Launch the game; in the Asset Browser add Classroom, then School Grounds in one click each.
   Confirm the Outliner shows two layers with 349 and 341 parts, separate from Props, and the
   Inspector layer subject shows source, state and settings.
2. Select the grounds layer, set position/rotation/uniform scale; confirm only exterior geometry
   moves while classroom/props/actor/lighting/sky stay. Enter a non-uniform or zero scale; confirm
   it is refused with a diagnostic and the layer is unchanged; undo/redo placement.
3. Disable grounds collision; walk in play mode against exterior geometry (no obstruction) and
   classroom walls (still block). Hide the grounds; confirm parts disappear from rendering,
   viewport selection/counts; unlock/lock and verify edits/removal blocked while locked.
4. Make the grounds editable, edit/delete/duplicate a part; undo/redo. Rename the layer, remove
   it and undo/redo. Make a second room, add the same grounds with an offset, switch back and
   forth and confirm no reload hitch/stale scenery (debug load timing/readout).
5. Register/save a scenario with linked + editable layers, reopen/reload the project, fork it;
   confirm layers/settings/edits match once and there are no duplicates. Open an older project
   and confirm empty zones stay empty and single-environment zones show one editable layer.
6. Corrupt/rename a part lookup in an editable test asset and reload the source (or use a test
   fixture); confirm the layer reports incompatible with zone/layer/source/reason, other layers
   work, and Reset to Source restores the layout at the same placement with undo.
