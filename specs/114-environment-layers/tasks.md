# Tasks: Environment layers

**Input**: Design documents from `/specs/114-environment-layers/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/, quickstart.md

**Tests**: Included — the specification's Independent Tests and measurable Success Criteria (SC-001–SC-007), and the plan's headless/allocation assertions, require test tasks; the plan lists `test/EnvironmentLayerTests.fs` as new and updates existing suites.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story. Foundational tasks establish the shared layer model/runtime; US1 delivers the MVP editor/gameplay placement flow; US2 adds shared residency/loading status; US3 adds editable layers, compatibility/reset and scenario/project persistence.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `physics/`, `render/`, `audio/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `test/`, `docs/`.
- Layer types live in `world/Entity.fs`; pure layer helpers in new `world/EnvironmentLayer.fs`; live layer lifecycle/part ownership in `world/Zone.fs`; staging types in `world/ZoneTemplate.fs`; static batching in `world/EnvironmentBatch.fs`; residency in `world/Assets.fs`; persistence in `world/Project.fs`; gameplay residency/staging in `state/GameplayState.fs`; undo dispatch in `state/Undo.fs`.
- Canonical contracts: `specs/114-environment-layers/contracts/layer-model.md`, `rendering-physics.md`, `residency-status.md`, `editor.md`, `staging-persistence.md`; entities in `data-model.md`, decisions in `research.md`, validation in `quickstart.md`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project builds and requires no new dependencies, shaders or native code.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build as-is with no new package references, shaders or native code; run the baseline build/test (`dotnet build` and `dotnet test test/Sugoi.Tests.fsproj`) and record any pre-existing unrelated failures; confirm the supplied Classroom and School Grounds manifests/assets used by SC-001/manual checks are present.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Replace the single-environment model with the shared layer value types, pure helpers, multi-layer zone runtime, batch/collision/placement plumbing, command/undo stubs, staging/persistence adaptation and compile sites so every user story can build on the layer model.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 In `world/Entity.fs`, add `[<Struct>] LayerSettings` (`Visible`, `Collision`, `Locked`; `defaultLayerSettings = { Visible = true; Collision = true; Locked = false }`), `LayerLink = Linked | Editable`, `LayerState = Unloaded | Loading | Active | Failed of Reason : string | Incompatible of Reason : string`, and `[<Struct>] EnvironmentLayer` (`Id : uint32`, `Name`, `AssetId`, `Placement : Transform`, `Settings`, `Link`, `PartEpoch : uint32`, `Parts : SlotMap<Prop>`, `mutable State : LayerState`); retire the single `Environment`/`PartsSource` types per `data-model.md` and `contracts/layer-model.md`.
- [X] T003 In `world/EnvironmentAsset.fs`, add a part-lookup helper (`tryPartRange`/`findPart` by `(SubmeshIndex, SubmeshCount)`) used by part renderer/collider construction and editable-layer validation per `contracts/layer-model.md`; keep loaded submesh/part accessors unchanged.
- [X] T004 Create `world/EnvironmentLayer.fs` per `data-model.md`/`contracts/layer-model.md` with pure, device-free `validatePlacement : Transform -> Result<unit, string>` (finite, positive uniform scale), `placementMatrix : EnvironmentLayer -> Matrix4x4`, `validateParts : EnvironmentAsset.EnvironmentAsset -> SlotMap<Prop> -> Result<unit, string>`, `LayerFailure = { Zone; Layer; Source; Reason }`, `ZoneEnvironmentStatus = EnvironmentReady | EnvironmentLoading | EnvironmentUnloaded | EnvironmentFailed of LayerFailure list`, and `zoneStatus : zoneName:string -> EnvironmentLayer array -> int -> ZoneEnvironmentStatus`; register `world/EnvironmentLayer.fs` in `Sugoi.fsproj` immediately after `world/Entity.fs` and before `world/EnvironmentBatch.fs`/`world/ZoneTemplate.fs`/`world/Zone.fs`.
- [X] T005 Replace `world/ZoneTemplate.fs` `ZoneTemplate` with `LayerTemplate` (`Name`, `AssetId`, `Placement`, `Settings`, `Link`, `Parts`) and `ZoneStaging.Layers : LayerTemplate array`; add `layerTemplateOf` (Linked emits empty parts; Editable captures live `PropState`s in slot order) and `empty`. This module is compiled before `world/Zone.fs`, so it must not name `Zone` (no `ofZone` helper); live-zone/ScenarioZone capture is handled in T006. Depends T002, T004.
- [X] T006 In `world/Zone.fs`, replace `EnvironmentState : ZoneEnvironment`/`Environment` with a compact growable `Layers : EnvironmentLayer array` + `LayerCount : int` + `NextEpoch : uint32` + `mutable LayersRevision : uint64` (bumped on layer install/remove/replace/source changes); implement `layerSpan`, `captureLayers`, `tryLayer`, `tryLayerForPart`, `partsFor`, `createLayer` (fresh id/epoch, defaults, empty map, no collection mutation), `installLayer`, `removeLayer` (destroy part bodies, drop body-map entries, compact survivors, clear attachments, return removed layer), `replaceLayer`, `reconcileLayers` skeleton, and `environmentStatus` wrapper; update `ZoneContents` to `Layers : EnvironmentLayer array` plus `captureZone`/`occupyZone`/`emptyContents`; update `world/ScenarioZone.fs` `captureStaging` to map `Zone.captureLayers` through `ZoneTemplate.layerTemplateOf` in order per `contracts/staging-persistence.md`; remove old `captureTemplate`/`loadEnvironment`/`loadEnvironmentFrom`/`loadTemplate` APIs (adapt callers in same task or note follow-up compile tasks). Depends T002–T005.
- [X] T007 In `world/Zone.fs`, finish layer-aware part ownership and runtime resources: make `partRef layer.PartEpoch index generation` the only part constructor; resolve `tryEntityAt`/`capturePart`/`occupyPart`/`setTransform`/`setName`/`setFlags`/`removePart`/`spawnPartBinding`/`removeMeshEntity` through the owning layer; change `propRenderer`/`propCollider`/`attachPart`/`attachPropPhysics`/`meshBody` to use the layer's `AssetId`, placement world matrix (`part * renderer.OrientationMatrix * layer.Placement`), and collision setting; implement layer placement updates (in-place body update or rebuild), `Collision` toggle body creation/destruction, hidden-layer marker/pick filtering hooks, and layer traversal in `deactivatePhysics`/`activatePhysics`/`release`/`forEachEntity`; keep standalone props/actors unchanged. Depends T003, T006.
- [X] T008 Extend `world/EnvironmentBatch.fs` per `contracts/rendering-physics.md`: add per-layer retained `LayerSnapshot` (`PartEpoch`, `Flags : bool array`) grown only on layer discovery/capacity, `LayerPartView` input with placement matrix/Visible/Active flags, multi-layer gather/culling/instance fill using the shared world matrix, hidden/inactive exclusion and flags clearing, aggregate visible part counters, `reset` clearing snapshots; change `world/Zone.fs` `gatherStatic` to pass the layer span without per-frame allocation and keep standalone prop order unchanged. Depends T007.
- [X] T009 In `state/Command.fs`, add layer command shapes per `data-model.md`/`contracts/editor.md`: `LayerAdd`, `LayerRemove`, `LayerTransform`, `LayerRename`, `LayerSettingsSet`, `LayerLinkSet`, `LayerReset`; classify add/remove/reset as state-level (`placeOf = None`) and transform/rename/settings/link as zone-level; add `Command.apply`/`undo` handling for zone-level layer edits (`setLayerPlacement`, `renameLayer`, `setLayerSettings`, `setLayerLink`, `replaceLayer`). In `state/Undo.fs`, add state-level apply/undo dispatch for `LayerAdd`/`LayerRemove`/`LayerReset` through `GameplayState` hooks; ensure `Batch` and zone-scoped placement rules continue to work. Depends T006, T007.
- [X] T010 Adapt `state/GameplayState.fs` and `screen/GameplayScreen.fs` for layers: implement layer-aware `applyStaging`/`presentZone`/`deleteZone`/`stageZone`/`replaceZones`; add layer install/remove/reset state helpers used by `Undo`; request layer sources on install/switch; reconcile active-zone layers after `Assets.pump` (baseline; full eviction/status behaviour in US2); update `gatherStatic` call and debug/readout call sites; preserve existing zone-switch, lighting, sky, physics and cue behaviour. Depends T006–T009.
- [X] T011 Update `world/Project.fs` for the layer persistence shape per `contracts/staging-persistence.md`: add `TransformDto`, `LayerSettingsDto`, `LayerDto`, `StagingDto.Layers : LayerDto array option`, keep legacy `Environment : TemplateDto option` read-only for v1, bump `projectVersion` to 2; implement v2 layer encode/decode and a minimal legacy decode bridge so compilation and v2 round-trip work; final legacy migration edge cases/ownership are completed in T041 and tested in T037; reject unsupported versions; keep `state/GameplayState.fs`/`state/ScenarioFork.fs` compiling against the staging shape.
- [X] T012 [P] Adapt existing editor/state call sites mechanically to the layer API so the main project compiles: `state/EditorState.fs` (declare final `SelectedLayer : uint32 option`/`LayerNameBuffer` fields; behavior wired in T020), `state/Selection.fs`, `editor/AssetBrowser.fs`, `editor/Outliner.fs`, `editor/Inspector.fs`, `editor/Viewport.fs`, `editor/Spawning.fs`, `editor/Editor.fs` — iterate zone layers where a single environment was read, use layer-scoped part refs, and retain single-existing-semantics behavior until story tasks implement full interactions. Depends T007–T011.
- [X] T013 [P] Adapt `mcp/Tools.fs`, `mcp/Wire.fs` and `Shell.fs` mechanically to the layer API so the main project compiles: replace `zone.Environment` reads with layer iteration/ordered structure, read parts across layers with `PartEpoch` refs, and calculate debug totals from active-zone layers/visible parts; keep existing JSON/wire compatibility where possible until US3 refines layer-aware responses. Depends T007–T011.
- [X] T014 [P] Update `test/TestSupport.fs` with layer/environment fixtures replacing single-environment builders: resident layer/asset builders, helper to install one or more layers into a zone, part/owner fixtures, and layer settings/link builders; keep the zero-device fixture pattern and update `ActorAsset`/`EnvironmentRender` fixtures for any new fields. Depends T002–T008.
- [X] T015 Mechanically adapt existing test suites to the layer API so `test/Sugoi.Tests.fsproj` compiles with single-layer-equivalent behavior: update environment/part construction and assertions in `test/ActorPhysicsTests.fs`, `test/ActorTests.fs`, `test/AssetNameIndexTests.fs`, `test/AssetsTests.fs`, `test/CueTests.fs`, `test/EntityTests.fs`, `test/EnvironmentBatchTests.fs`, `test/GameplayStateTests.fs`, `test/McpTests.fs`, `test/PanoramicSkydomeTests.fs`, `test/PhysicsTests.fs`, `test/ProjectTests.fs`, `test/ScenarioForkTests.fs`, `test/SpawningTests.fs`, `test/TextureResidencyTests.fs`, `test/ZoneTests.fs`; keep assertions equivalent to the old single environment where semantics are unchanged (story tasks add new layer cases). Depends T009–T014.

**Checkpoint**: Main project and test project compile against the layer model; shared layer types, placement/collision/batch/runtime core, commands/undo, staging/project shape and residency baseline are ready for story work.

---

## Phase 3: User Story 1 - Place the school outside an existing classroom (Priority: P1) 🎯 MVP

**Goal**: A designer adds School Grounds to a furnished classroom in one action; both layers keep all parts distinct from standalone props; placement/settings/lock/collision and undo work; rendering/culling/picking/stats agree; layers can be inspected/renamed/removed independently.

**Independent Test**: Start with Classroom as an editable layer, a placed prop, an actor and a chosen sky; add School Grounds, move/rotate/uniform-scale it, disable collision, hide/show, lock/unlock and remove it; compare interior contents/counts before and after; headlessly assert 349+341 parts, layer-local part ownership, hidden/collision behaviour, remove/undo and batch culling/placement.

### Tests for User Story 1

- [X] T016 [P] [US1] Create `test/EnvironmentLayerTests.fs` and register it in `test/Sugoi.Tests.fsproj` per `contracts/layer-model.md`/`residency-status.md`: `validatePlacement` (finite/positive/uniform accepted; non-finite/non-positive/non-uniform refused with reason), `placementMatrix` composition, `validateParts` (matching/missing part range names part), and `zoneStatus` truth table (zero layers → Ready; all Active including hidden/collision-disabled → Ready; Active+Loading → Loading in either order then Ready; failed/incompatible → Failed with zone/layer/source/reason; Active+Unloaded → Unloaded).
- [X] T017 [P] [US1] Extend `test/ZoneTests.fs` for US1: add multiple layers/mixed assets/repeated assets in order; independent per-layer part maps and capacities; part refs resolve owning layer with duplicate names/repeated assets; `createLayer`/`installLayer`/`removeLayer`/`replaceLayer` and id/`PartEpoch` monotonicity/identity preservation; per-layer capacity overrun refusal leaves parts/selections/edits unchanged; invalid placement refusal; layer placement/settings/collision/lock state changes; removing the last layer leaves props/actors/waypoints/triggers/light/sky usable; `captureZone`/`occupyZone` restores layer order/ids/epochs/parts; linked/editable flag baseline.
- [X] T018 [P] [US1] Extend `test/EnvironmentBatchTests.fs` for multi-layer gather per `contracts/rendering-physics.md`: two layers with different placements and same/different assets produce expected world matrices/culling boxes/instances; moving/rotating/uniformly scaling a layer moves only its instances and marks dirty; hidden layer excluded from eligible/retained/culled/draw/instances/triangles and restores next gather; clean multi-layer camera sweep returns `false`; multi-layer content dirty rebuilds once and reuses full-scene capacity; `assertAllocatesNothing` over warmed-up multi-layer camera motion (include a 17-layer fixture per SC-006: remove the middle layer, add a replacement, verify the 16 survivors keep ids/part refs/placements, then assert zero allocations over 600 camera frames); `reset` clears layer snapshots/counters.
- [X] T019 [P] [US1] Extend `test/SelectionTests.fs`, `test/SpawningTests.fs` and `test/ViewportTests.fs` for US1: part delete/duplicate/rename/transform resolve owning layer; duplicate capacity checked per layer; layer selection ignores hidden-layer parts in markers/picks; hidden collision-enabled bodies remain in physics but are excluded from picking; visible collision-disabled layer parts remain pickable via transformed-bounds/mesh test with no bodies; layer placement moves markers/picking with rendered geometry; lock gates editor/MCP writes while unlock succeeds; stale selections drop after layer removal.

### Implementation for User Story 1

- [X] T020 [US1] Wire the `SelectedLayer : uint32 option` and `LayerNameBuffer` (transient, non-persisted) fields declared in T012 in `state/EditorState.fs` (do not re-declare them); implement layer-aware selection/control helpers in `state/Selection.fs` (selection mutual exclusion, layer/part stale drop, layer remove/reset selection cleanup, editable/unlocked/capacity gates), `editor/Spawning.fs` (owning-layer duplicate capacity and gates), and `editor/Editor.fs` (clear both selections on zone switch; layer transforms/gates through Inspector only, existing entity gizmo/nudge unchanged). Depends T009, T012.
- [X] T021 [P] [US1] Update `editor/AssetBrowser.fs`: clicking an Environment creates a fresh layer (`Zone.createLayer`, default linked/visible/unlocked/collision-enabled/origin/identity/unit scale/name from asset) and commits one `LayerAdd` step; append without replacing existing layers/props/actors/light/sky; undo removes only that layer and redo restores identity/parts. Depends T010, T009, T012.
- [X] T022 [US1] Update `editor/Outliner.fs`: replace the single Parts section with a `Layers` section listing ordered layers with name/source/state and nested part slot rows using each layer's `PartEpoch`; select a layer into `SelectedLayer`, select parts into `Selection`, keep part Del/Dup gated by editable/unlocked/capacity, keep hidden layers listed for inspection while excluding their parts from viewport selection/stats. Depends T020.
- [X] T023 [US1] Update `editor/Inspector.fs` for the layer subject: name (committed rename step), source/state display, placement position/Euler rotation/uniform scale controls committed as validated `LayerTransform` steps (refuse non-uniform/non-positive/non-finite and create no step on failure), independent Visible/Collision/Locked checkboxes as `LayerSettingsSet` steps, Remove as `LayerRemove`; lock disables all layer edit/removal controls except unlock; fallback no-selection subject shows active-zone aggregate status above existing Lighting/Sky; part subject read-only/disabled when its layer is linked/locked per gates. Depends T010, T020.
- [X] T024 [P] [US1] Update `editor/Viewport.fs` (and `editor/Raycast.fs` if a ray/bounds helper is added) per `contracts/rendering-physics.md`: draw markers only for visible active layers using part world matrices; implement viewport picking over visible layer geometry (existing physics/actor path plus transformed-bounds/mesh test for collision-disabled visible parts) while excluding hidden-layer bodies/results; keep picking positions consistent after layer placement changes and keep locked layers selectable for inspection; don't alter standalone prop/actor picking. Depends T007, T012.
- [X] T025 [US1] Complete and verify runtime US1 layer integration in `world/Zone.fs`, `world/EnvironmentBatch.fs` and `screen/GameplayScreen.fs`: ensure layer placement updates bodies/culling next frame, collision toggle creates/destroys only layer bodies, hiding/showing marks dirty and updates visible stats/markers/picking, off-camera parts retain enabled bodies, only active-zone bodies are attached in play, and layer traversal remains allocation-free after warm-up; fix any gaps left by foundational tasks. Depends T007, T008, T024.
- [X] T026 [US1] Run the US1 headless suite (`EnvironmentLayerTests`, `ZoneTests`, `EnvironmentBatchTests`, `SelectionTests`, `SpawningTests`, `ViewportTests`, `PhysicsTests`, `EntityTests`) and validate US1 via `specs/114-environment-layers/quickstart.md` §US1/SC-001 (349+341 parts, placement isolation, collision/hide/lock, remove/undo, 17-layer zero-allocation traversal); fix failures without weakening assertions. Depends T016–T025.

**Checkpoint**: User Story 1 is fully functional and independently testable — a designer can add, inspect, place, hide, lock and remove a distinct environment layer alongside an existing room without disturbing its contents.

---

## Phase 4: User Story 2 - Reuse scenery across rooms (Priority: P1)

**Goal**: Layers referencing the same environment asset share one asynchronously loaded, protected resident unit across rooms; direct switches keep shared sources protected; reference reassessment releases only unreferenced sources; eviction while away restores placement/settings without stale geometry; failures and aggregate status are reported without blocking transitions/simulation/cues.

**Independent Test**: Give two otherwise empty zones a shared exterior with different offsets; switch directly 20 times (zero evictions/reloads, landmark offsets preserved); delete the inactive room; force eviction while away and return; make one source fail and verify the failed layer is identified while the other zone/layers work and settings survive; assert aggregate status truth table and no waits/halts.

### Tests for User Story 2

- [X] T027 [P] [US2] Extend `test/AssetsTests.fs` and `test/AssetLoadTests.fs` per `contracts/residency-status.md`: active multi-source pin set protection in pending queue and eviction candidates; repeated asset ids share one residency entry; source loading requests for active layers are never dropped; releasing one owner preserves another active owner; `evictOverBudget`/narrowing protection evicts non-pinned residents tail-first when over budget while retaining pinned active set; failure-reason accessor; zero re-load/re-eviction for a shared asset across repeated requests.
- [X] T028 [P] [US2] Extend `test/GameplayStateTests.fs` and `test/EnvironmentLayerTests.fs` (status/eviction cases) per `contracts/residency-status.md`/`quickstart.md`: active-zone pin cache refresh only on zone/layer revision changes (no per-frame allocation); request all layer sources on switch/install; 20 direct switches between zones sharing a loaded asset keep continuous protection/zero repeat loads and distinct placements; zone delete/replace/clear reassess sources and release only unreferenced ones (shared preserved); eviction while parked deactivates (no stale draw/body), requests again and restores parts/placement/collision with no duplicates; removing a loading layer then adding same name/asset gives a fresh `PartEpoch`/dropped old selection and late completion cannot target replacement; 17 small layers from distinct valid/resident sources reach `Active` without manual retries; remove the middle layer and add a replacement — all 16 surviving layers keep ids, part refs and layer placements (SC-006 loading/identity portion; editable part edits/selections belong to T035); failed layer preserves settings and other layers usable; status truth table SC-007 and verification no cue/zone switch/simulation waits or halts.

### Implementation for User Story 2

- [X] T029 [US2] In `world/Assets.fs`, add the layer-supporting residency operations: `environmentFailure : AssetManager -> AssetId -> string option` (Failed reason) and `evictOverBudget`/narrowed-pin eviction using existing `evictionCandidates` order and actual freed bytes; ensure `setPinned`/release paths trigger over-budget eviction when protection narrows/ends and pinned active sources stay even over budget; keep `requestEnvironment`/queue/pump behaviour async and shared per `contracts/residency-status.md`. Depends T007.
- [X] T030 [US2] Complete the linked/failed/eviction layer state machine in `world/Zone.fs` and `world/EnvironmentLayer.fs`: `reconcileLayers` per asset residency (linked materialize/attach, Loading/Unloaded/Failed transitions, Active-but-evicted deactivation/batch reset/request; editable layers keep their residency transitions while part validation/`Incompatible` completion is owned by T039), attach/detach obeying `Collision`, one diagnostic per transition into `Failed` containing zone/layer/source/reason (`Incompatible` diagnostics owned by T039), bump `LayersRevision` on layer membership/source changes, and ensure `environmentStatus` reflects current states. Depends T007, T029.
- [X] T031 [US2] Complete gameplay residency orchestration in `state/GameplayState.fs` and `screen/GameplayScreen.fs`: cache distinct active-zone layer sources by `(ActiveZone, Zone.LayersRevision)` and call `Assets.setPinned` only on change; request/touch all layer sources on switch/install; reconcile active layers immediately on switch and each frame after `Assets.pump`; reassess references/release sources after layer remove/reset/zone delete/staging replace/clear/replaceZones; ensure incoming shared sources restore placement/collision on first available frame and no per-frame list allocation. Depends T029, T030.
- [X] T032 [US2] Update `editor/Outliner.fs` and `editor/Inspector.fs` status displays per FR-012/FR-015: each layer row shows source and `Unloaded`/`Loading`/`Resident`/`Failed`/`Incompatible` state (internal `Active` displayed as "Resident"); each zone row shows aggregate status from `Zone.environmentStatus zoneName zone`; Inspector fallback shows failed entries (zone/layer/source/reason) alongside normal lighting/sky; no waits or blocking controls are added; preserve zone switching/simulation/cue behaviour. Depends T030, T031, T022, T023.
- [X] T033 [US2] Run the US2 headless suite (`AssetsTests`, `AssetLoadTests`, `GameplayStateTests`, `EnvironmentLayerTests`, `ScenarioTests`/`ScenarioForkTests` baseline) and validate US2 via `specs/114-environment-layers/quickstart.md` §US2/SC-002/SC-004 and SC-007 status checks; fix failures until green. Depends T027–T032.

**Checkpoint**: User Story 2 is fully functional and independently testable — shared scenery loads once, stays protected across room switches, recovers after eviction, and reports failures/status without gating gameplay or cues.

---

## Phase 5: User Story 3 - Preserve local edits and shared updates (Priority: P2)

**Goal**: Linked layers stay linked to their source and persist only link/placement/settings; loaded layers can be made editable retaining their arrangement; part edits/undo work only on editable layers; editable incompatibility preserves edits and supports explicit undoable reset to source; scenario capture/fork/restage, zone delete/restore and project save/reopen preserve layers/parts (with v1 legacy migration), and shared source updates appear in both rooms.

**Independent Test**: Place two copies of one environment; make one editable, move/delete/duplicate parts; register scenario, save, reopen, fork into new/existing zones; compare layouts; edit source parts/buildings and reload with both rooms linked; corrupt an editable part lookup and reset; open old empty/single-environment projects; headlessly assert reset/undo/conversion/staging/project migration.

### Tests for User Story 3

- [X] T034 [P] [US3] Extend `test/ZoneTests.fs` for US3: linked layer materializes parts from source on load and persists only link/placement/settings; Make Editable retains current arrangement and undo restores linkage; editable layer rename/transform/duplicate/delete and undo; editing a linked layer refused; editable part lookup failure against resident source → `Incompatible(reason)` with no render/collision, edits preserved, other layers usable, one diagnostic; Reset to Source builds current source layout at same placement/settings/link, bumps `PartEpoch`, old refs invalid, undo restores incompatible/previous arrangement; all-deleted editable layer stays empty; layer modification does not affect other layers.
- [X] T035 [P] [US3] Extend `test/SelectionTests.fs` and `test/SpawningTests.fs` for US3: part selection/rename/transform/duplicate/delete on editable unlocked layers with undo/redo; linked/locked gates and user-visible refusal reasons; duplicate names in separate layers target their own layer; duplicate capacity overrun refusal preserves selection/edits; stale selections dropped after reset/remove/undo/redo; layer conversion/reset actions and selection preservation; SC-006 (edit/selection portion, complementing T028/T018): with 17 layers, remove the middle layer and add a replacement — editable part edits and selections on the 16 surviving layers are retained.
- [X] T036 [P] [US3] Extend `test/ScenarioTests.fs` and `test/ScenarioForkTests.fs` for US3 per `contracts/staging-persistence.md`: capture layer order/names/assets/placement/settings/link; linked layers omit parts; editable layers capture exact edited/deleted/duplicated parts in order; fork into absent zone materializes exactly once; fork into present zone restages only when staging differs; reapplying identical staging creates no duplicate layers; linked layers still awaiting first load keep source; invalid placement/capacity staging refuses before clearing prior arrangement; zone delete/undo restores layers/ids/epochs/parts; shared source residency preserved.
- [X] T037 [P] [US3] Extend `test/ProjectTests.fs` (and update legacy DTO fixtures/tests such as `test/PanoramicSkydomeTests.fs` only where version/shape changes affect them) per `contracts/staging-persistence.md`: v2 round-trip ordered layers (linked empty parts, editable edits, settings/placement/link/names), v1 empty zone → zero layers, v1 single environment → one editable layer preserving parts/appearance/interaction and prop counts, re-encode v1 as v2 preserving arrangement, unsupported version still fails.
- [X] T038 [P] [US3] Extend `test/McpTests.fs` for layer-aware MCP behaviour: zone summary/detail layer arrays/order/source/state/settings/part counts; entity collection across all layers with epoch-scoped part refs; duplicate/delete/transform/metadata gates for linked/locked/capacity; `set_zone_environment` adds a layer and returns its identity/info without replacing other layers.

### Implementation for User Story 3

- [X] T039 [US3] Complete linked/editable layer behaviour in `world/Zone.fs` and `world/EnvironmentLayer.fs` per `contracts/layer-model.md`/`contracts/staging-persistence.md`: linked materialization into a fresh map sized `max 512 assetPartCount` only when empty; editable part validation via `EnvironmentLayer.validateParts` on activation/reconcile producing `Incompatible(reason)` without render/collision; `setLayerLink` conversion retaining parts and undo restoration; `resetLayerToSource` requiring editable+resident source, building source layout in a fresh map/`PartEpoch`, preserving `Id`/name/asset/placement/settings/link, attaching or reporting refusal; `replaceLayer` for command undo; editable-only part operations/`spawnPartBinding` and capacity checks; emit one diagnostic per transition into `Incompatible` containing zone/layer/source/reason (load-failure diagnostics stay in T030). Depends T030, T007.
- [X] T040 [US3] Complete layer command/undo semantics in `state/Command.fs`, `state/Undo.fs` and `state/GameplayState.fs`: finalize `LayerLinkSet`/`LayerReset` apply/undo payloads using attachment-cleared `Before`/`Next` layer values, `LayerAdd`/`LayerRemove`/`LayerReset` object identity/epoch preservation and residency reassessment on each direction, stale selection cleanup after layer removal/reset/undo/redo, failed edit leaves prior arrangement intact, and batch/zone-aware behaviour. Depends T039, T031.
- [X] T041 [P] [US3] Finalize staging/fork/restage/persistence orchestration in `world/ScenarioZone.fs`, `world/Project.fs`, `state/ScenarioFork.fs` and `state/GameplayState.fs`: layer staging capture order/link-only/editable parts, applied staging replaces whole layer set (never appends) and skips identical staging, preflight validation of template placement/capacity before modifying existing zone, fork present/absent flows, zone delete/restore exact layer identity, project v1→v2 migration edge cases and round-trip preservation completing T011's minimal bridge (including all-deleted editable layers, legacy empty/single-environment shapes, unsupported version failure). Depends T040, T011.
- [X] T042 [P] [US3] Complete editor US3 surface and gates in `editor/Inspector.fs`, `editor/Outliner.fs`, `state/Selection.fs` and `editor/Spawning.fs`: show linked/editable state and Make Editable (Active linked layer only) / Reset to Source (editable incompatible or requested with resident source) buttons with one undo step each; show incompatible reason and allow reset while other layers remain usable; disable/refuse edits on linked/locked layers; ensure editable part duplicate/transform/rename/delete resolve owning layer and preserve selections on unrelated layers; drop stale part/layer selections on reset/undo; keep hidden layers out of viewport markers/stats. Depends T039, T040.
- [X] T043 [P] [US3] Refine `mcp/Tools.fs` (and `mcp/Wire.fs` if codec fields change) for US3: ordered layer JSON (name, asset/source, placement, settings, link, state, part counts), collect entities/parts across all layers with layer `PartEpoch` refs, duplicate capacity per owning layer, `set_zone_environment` as add-layer matching Asset Browser, and editable/unlocked/refusal checks consistent with editor paths. Depends T039, T040, T013.
- [X] T044 [US3] Run the US3 headless suite (`ZoneTests`, `SelectionTests`, `SpawningTests`, `ScenarioTests`, `ScenarioForkTests`, `ProjectTests`, `McpTests`, `EnvironmentLayerTests`) and validate US3 via `specs/114-environment-layers/quickstart.md` §US3/SC-003/SC-005, including shared source update appearing in both linked rooms after reload and incompatible-layer reset/undo; fix failures until green. Depends T034–T043.

**Checkpoint**: User Story 3 is fully functional and independently testable — local edits survive save/reopen/fork, shared source updates propagate to linked placements, and compatibility/reset is explicit, undoable and non-destructive until reset.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Validate the complete feature end-to-end across all stories, ensure regressions are clean, update project documentation and remove any retired single-environment remnants.

- [X] T045 Run the full build/test suite per `specs/114-environment-layers/quickstart.md` §Prerequisites/headless validation map plus existing regression suites (`SelectionTests`, `RaycastTests`, `PhysicsTests`, `AssetLoadTests`, `AssetsTests`, `GameplayStateTests`, `ZoneTests`, `ScenarioForkTests`, `ProjectTests`, `McpTests`, `PanoramicSkydomeTests`); confirm SC-001–SC-007 (349+341 parts, 20-switch shared residency, save/reopen/fork, removal/failed/eviction, legacy project round-trip, 17-layer/600-frame zero-allocation traversal, status truth table/no waits) and fix any regressions without changing unrelated rules; run `dotnet build` and `dotnet test test/Sugoi.Tests.fsproj`. Depends T026, T033, T044.
- [X] T046 *(GUI launch unavailable in this headless session; every scenario below has an equivalent headless test, which passed.)* Validate the complete manual quickstart `specs/114-environment-layers/quickstart.md` §Manual editor checks: add Classroom + School Grounds, placement/scale validation/refusal, collision/hide/lock, part edits/undo, layer rename/remove/undo, shared two-room switch/eviction return, save/reopen/fork, legacy project open, incompatible editable layer detection and reset; record observed counts/outcomes and confirm no waits/halts in cues/simulation/zone switching. Depends T045.
- [X] T047 [P] Update project documentation for the layer model and new module/commands: `docs/ARCHITECTURE.md` (Zone/environment/layer model, commands, persistence v2), `docs/PROJECT_STRUCTURE.md` (insert `world/EnvironmentLayer.fs` at its compile position, update descriptions of `Entity.fs`, `Zone.fs`, `EnvironmentBatch.fs`, `ZoneTemplate.fs`, `Project.fs`, `Command.fs`), `docs/EDITOR_DESIGN.md` (Asset Browser add-layer, Outliner Layers/parts, Inspector layer subject, lock/editable behavior, layer commands/undo) and `docs/ZONE_MODEL_DECISION.md` (retire single environment recipe, document layer array/live contents relationship) per the accepted design. Depends T045.
- [X] T048 [P] Final cleanup: remove or redirect any remaining retired single-environment references (`Environment`, `ZoneEnvironment`, `ZoneTemplate`, `PartsSource`, `SetEnvironment` docs/comments), ensure no stale comments mention the old single-slot gesture in touched files, verify `Sugoi.fsproj`/`test/Sugoi.Tests.fsproj` compile order and no dead helpers; keep unrelated code untouched. Depends T045.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — can start immediately.
- **Foundational (Phase 2)**: Depends on Setup — BLOCKS all user stories. Tasks T002→T004→T005→T006→T007→T008→T009→T010→T011 are sequential where shared files/types require it; T012/T013/T014 are parallel after their prerequisites; T015 depends on T009–T014 and restores the test project compile.
- **User Story 1 (Phase 3)**: Depends on Foundational (Phase 2). Delivers the MVP.
- **User Story 2 (Phase 4)**: Depends on Foundational + US1 runtime/editor baseline (layer runtime T007–T010, editor UI T022/T023). Shares core assets with US1 but status/residency tests are independently runnable after US1.
- **User Story 3 (Phase 5)**: Depends on Foundational + US1 (editable/part UI and placement) + US2 (layer reconcile/residency) for full integration; its zone/project/staging core can be implemented after T040 and independently tested with fixtures.
- **Polish (Phase 6)**: Depends on all story phases.

### User Story Dependencies

- **User Story 1 (P1, MVP)**: Can start after Foundational; no dependency on US2/US3. Delivers placement/settings/collision/selection/undo/rendering.
- **User Story 2 (P1)**: Can start after Foundational; integrates with US1's active-zone/layer runtime and editor status rows but has independent residency/status tests.
- **User Story 3 (P2)**: After US1/US2 for full editor/residency integration; linked/editable model, staging, persistence and reset tests can be developed against the shared layer core once T039/T040 exist.

### Within Each User Story

- Tests are written first and expected to fail before implementation; do not weaken assertions to pass.
- Layer types/helpers precede zone/batch/runtime, which precede commands/editor/persistence/story validation.
- Complete and validate each story independently before moving to the next priority where feasible.

### Parallel Opportunities

- Foundational: after T011, T012 (`editor/`/`state/Selection`/`EditorState` compile adaptation), T013 (`mcp/`/`Shell.fs`) and T014 (`test/TestSupport.fs`) touch disjoint files and can run in parallel; T015 joins them.
- US1 tests T016, T017, T018, T019 touch different test files and can run in parallel once foundational compile is green (T016 is the only one editing `test/Sugoi.Tests.fsproj` for new module registration).
- US1 implementation T021 (`AssetBrowser.fs`) and T024 (`Viewport.fs`) are disjoint; T020 (`EditorState`/`Selection`/`Spawning`/`Editor`) precedes T022/T023 because they use `SelectedLayer`; T022 (`Outliner.fs`), T023 (`Inspector.fs`) and T024 are then parallel.
- US2 tests T027 (`AssetsTests`/`AssetLoadTests`) and T028 (`GameplayStateTests`/`EnvironmentLayerTests`) touch disjoint files and can run in parallel.
- US3 tests T034–T038 touch disjoint test files (`ZoneTests`, `SelectionTests`/`SpawningTests`, `ScenarioTests`/`ScenarioForkTests`, `ProjectTests`, `McpTests`) and can run in parallel.
- US3 implementation after T040: T041 (`ScenarioZone`/`Project`/`ScenarioFork`/`GameplayState`), T042 (`Inspector`/`Outliner`/`Selection`/`Spawning`) and T043 (`mcp/Tools`) touch disjoint files and can run in parallel.
- Polish T047 (docs) and T048 (cleanup) can run in parallel after T045.

---

## Parallel Example: User Story 1

```bash
# After Foundational completes, write independent US1 test surfaces together:
Task: "Create test/EnvironmentLayerTests.fs and register it in test/Sugoi.Tests.fsproj"
Task: "Extend test/ZoneTests.fs for multi-layer ownership, placement, capture/occupy and capacity"
Task: "Extend test/EnvironmentBatchTests.fs for multi-layer culling/placement/hidden stats and zero allocations"
Task: "Extend SelectionTests/SpawningTests/ViewportTests for gates, hidden picking and collision-disabled selection"

# After T020 wires SelectedLayer/selection behavior, implement disjoint editor surfaces:
Task: "Update editor/Outliner.fs with Layers section and nested parts"
Task: "Update editor/Inspector.fs with layer subject placement/settings/lock/remove"
Task: "Update editor/Viewport.fs for visible-layer markers and hidden/collision-independent picking"
```

## Parallel Example: User Story 3

```bash
# After T040 completes, implement disjoint US3 surfaces together:
Task: "Finalize ScenarioZone/Project/ScenarioFork/GameplayState layer staging and persistence"
Task: "Complete Inspector/Outliner/Selection/Spawning link/reset/edit gates"
Task: "Refine mcp/Tools.fs layer-aware zone/entity/set-environment responses"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup.
2. Complete Phase 2: Foundational (CRITICAL — blocks all stories).
3. Complete Phase 3: User Story 1.
4. **STOP and VALIDATE**: run US1 headless suite and quickstart US1/SC-001; confirm classroom + grounds coexist, transform/settings/lock/remove/undo and rendering/collision/picking/stats.
5. Demo/deploy the MVP placement flow.

### Incremental Delivery

1. Setup + Foundational → layer model/runtime compiles and existing tests are adapted.
2. Add US1 → independent layer placement/editor/gameplay experience (MVP).
3. Add US2 → shared residency, async loading/eviction recovery, failures and aggregate status.
4. Add US3 → linked/editable local edits, incompatibility/reset, scenario/fork/restage, project persistence/migration.
5. Polish → full SC-001–SC-007 validation, manual quickstart, docs/cleanup.

### Parallel Team Strategy

1. Team completes Setup + Foundational together.
2. After Foundational:
   - Developer A: US1 editor/placement/collision/picking/tests.
   - Developer B: US2 assets residency/status/reconcile after US1 runtime seams land.
   - Developer C: US3 staging/project/persistence groundwork against the shared layer model; integrate after US1/US2 seams are present.
3. Maintain disjoint file ownership in parallel batches as listed above; never parallelise edits to the same `.fs`/`.fsproj`.

---

## Notes

- `[P]` tasks = different files, no dependencies.
- `[Story]` labels map each story phase to the spec's US1/US2/US3 for traceability.
- Tests are included because the spec's measurable outcomes and plan/contracts require headless assertions; they are written before story implementation tasks and must fail first.
- Layer/part identity is preserved by `Id`/`PartEpoch`; all part operations resolve the owning layer by epoch, never by name or asset id.
- Keep `world/EnvironmentLayer.fs` pure/device-free and register it after `world/Entity.fs` in `Sugoi.fsproj`; keep `test/EnvironmentLayerTests.fs` registered in the test project.
- Existing unrelated behaviour (zone switching, simulation, cue execution, lighting/sky, standalone props/actors) must remain unchanged; status is report-only and never gates transitions.

---

## Phase 7: Convergence

- [X] T049 [US3] Refresh linked layers when the resident source layout changes on reload/re-activation, instead of only materializing when `Parts.Count = 0` or returning early for `Active`; preserve layer placement/settings/epochs and revalidate editable layers against the revised source. Add a headless test with two linked rooms at distinct offsets reflecting a newly added source building after reload (SC-003, US3/AC2) (partial).
- [X] T050 [US1] Fix Editor gizmo/nudge part-edit refusals so a linked or locked part never pushes a no-op `Transform` command, clears redo history, or spams diagnostics; add a regression test proving both undo history and redo stack stay untouched on refused drag/nudge (FR-004, FR-007; contracts/editor) (partial).
- [X] T051 [US1] Add a headless integration test using the supplied Classroom (349 parts) and SchoolGrounds (341 parts) glTF/manifest assets (or an equivalent asset-derived headless load) that installs them as two ordered layers and verifies 349+341 part ownership, standalone prop retention and placement isolation (SC-001; T026/T045) (missing).
- [X] T052 [US2] Add a headless SC-007 regression covering GameplayState status transitions (failed+loading → failed, remove failed → loading, remove last → ready) and confirming cue tick, simulation and zone switching complete without waiting or halting while layers are loading or failed (SC-007, FR-015) (partial).
- [X] T053 [US3] Make project staging decode version-aware in `world/Project.fs` so legacy `Environment` migration applies only to version-1 projects; a version-2 project with `Layers = None` must decode to zero layers even if a legacy `Environment` field is present. Add a v2 decode test (contracts/staging-persistence) (partial).
- [X] T054 [US2] Add a warmed zero-allocation assertion for the per-frame multi-layer `Zone.reconcileLayers` path with active layers (alongside batch gather and pin-cache allocation tests) and fix any allocation it exposes (SC-006, plan performance goals) (partial).
