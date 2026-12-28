# Research: Layer proximity streaming

**Feature**: `118-layer-proximity-streaming` | **Date**: 2026-12-28

## D1 — Streaming mode representation, defaults and validation

### Decision

Replace `LayerSettings.Loaded : bool` with a discriminated-union streaming mode and a struct record
for proximity settings (`world/Entity.fs`):

```fsharp
[<Struct>]
type LayerProximity =
    { LoadDistance : float32     // margin beyond the layer's world AABB
      UnloadDistance : float32   // larger exit margin (hysteresis)
      DwellSeconds : float32 }

type LayerStreaming =
    | Manual of Loaded : bool
    | Proximity of LayerProximity

[<Struct>]
type LayerSettings =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreaming }

let defaultLayerSettings =
    { Visible = true; Collision = true; Streaming = Manual true }

let defaultLayerProximity =
    { LoadDistance = 8.0f; UnloadDistance = 12.0f; DwellSeconds = 2.0f }
```

`LayerProximity` validation (`EnvironmentLayer.validateProximity`):
- all three values finite;
- `LoadDistance >= 0`, `UnloadDistance >= 0`, `DwellSeconds >= 0`;
- `UnloadDistance >= LoadDistance`.

`LayerStreaming` is a normal reference DU (like `LayerLink`), matched by value; the proximity payload
is an inline struct so no per-frame heap allocation occurs. `LayerSettings` stays a struct; only
one reference field is added in place of the bool. No legacy `Loaded` field is kept.

### Mode-switch payload defaults

Because a DU carries only the active mode's payload, switching into a mode constructs its default
payload deterministically:

| Switch to | Settings |
| --- | --- |
| `Manual` | `Manual true` (never derived from runtime residency) |
| `Proximity` | `Proximity defaultLayerProximity` |

The destination payload is authored by the switch, while undo/redo preserves the previous variant
in the `LayerSettingsSet` command. Switching away from a mode discards that mode's previous payload;
there is no hidden side-channel copy of the inactive modes' settings.

### Rationale

The user's model is that `Manual` owns the loaded boolean and `Proximity` owns its thresholds; this
removes invalid combinations (e.g. `Proximity` with an unused boolean) and
keeps the authored data self-describing. The default `Manual true` preserves the effect of feature
117 for newly added layers. The explicit validation gives the Inspector/Selection a refusal path
without changing the command/undo shape.

### Alternatives considered

- **Keep `Loaded` beside `Streaming`.** Rejected: creates invalid combinations and two sources of
  truth for Manual; the user explicitly ruled out legacy migration.
- **A flat record with mode tag plus all optional fields.** Rejected: permits invalid states and
  loses the mode-specific payload pairing.
- **A separate `StreamedWanted` field in `LayerSettings`.** Rejected: runtime derived state must not
  enter authored settings, undo, or persistence.

## D2 — Source geometry AABB metadata and world bounds

### Decision

Add a JSON-only `Gltf.loadBounds (path: string) : Bounds` in `core/Gltf.fs`. It reads the glTF JSON
scene graph without loading `.bin` buffers, decoding geometry, decoding textures or touching GPU/Jolt
state:

1. Parse `nodes`, `meshes`, `accessors` and `scenes`/`scene` from the JSON root, using the same TRS
   convention as `Gltf.load` (`nodeWorld = nodeLocal * parentWorld`); reject node `matrix`, cycles
   and unsupported primitive modes consistently with the full loader.
2. Walk scene roots. For each node with a mesh, for each primitive read the `POSITION` accessor's
   `min` and `max` arrays, require exactly three finite numbers per bound and `Gltf.boundsValid`.
3. Union `Gltf.transformBounds nodeWorld primitiveBounds` for every referenced primitive.
4. Meshes not reachable from the active scene are ignored. Instanced mesh nodes contribute once per
   referencing node.
5. Fail with a readable message for missing/invalid `POSITION` min/max, non-triangle primitives,
   node `matrix`, cycles, unsupported skins/animations and an asset with no rendered geometry.

Add `LocalBounds : Gltf.Bounds option` to `EnvironmentAsset` metadata. For environments, `Assets.scan`
computes it with `Gltf.loadBounds` and stores `Some bounds`; a parse failure records the asset with
`LocalBounds = None` and `Residency = Failed reason` so that a layer referencing it reports the
failure when wanted (without requesting the source). Props leave `LocalBounds = None` (no layer
proximity use).

The layer's world AABB is a pure helper:

```fsharp
EnvironmentLayer.worldBounds layer asset =
    Gltf.transformBounds
        (Matrix4x4.CreateFromQuaternion asset.Orientation * EnvironmentLayer.placementMatrix layer)
        bounds
```

This includes the source node transforms (in the asset local bounds), the asset orientation and the
layer placement, matching the render transform order. It applies to Linked and Editable layers; local
part edits do not change the region.

### Rationale

The metadata must exist while the asset is `NotLoaded`, `Loading` or `Failed`; parsing only glTF JSON
accessor bounds and node transforms is cold, deterministic and cheap relative to full geometry and
texture decode. Computing from the scene graph matches visible geometry, avoids the false bounds of
`Gltf.Model.Bounds` (local positions without node transforms, including unreferenced meshes), and
keeps Jolt out of the residency decision (it only knows active collision bodies and exposes no
unloaded-layer bounds).

### Alternatives considered

- **Use `Gltf.Model.Bounds`.** Rejected: ignores node transforms and includes unreferenced meshes.
- **Query Jolt bodies / broadphase AABBs.** Rejected: unloaded layers have no bodies, collision-off
  layers have none even when loaded, and the wrapper exposes no shape bounds; it would be circular.
- **Author an explicit proxy box/sphere per layer.** Rejected for now: duplicates room extents and
  drifts when assets change; all current school layers share placement `(0,0,0)`, so an origin-based
  proxy would not distinguish rooms. Can be added later as an override if needed.
- **Cache bounds in a sidecar file.** Rejected: adds cache invalidation/versioning for data that the
  JSON already carries; scan-time JSON parse is the simpler single source of truth.
- **Exact vertex-level bounds.** Not needed: `transformBounds` of the primitive AABB is conservative
  (never under-approximates rendered geometry) and sufficient for streaming margins.

## D3 — Runtime wanted state and per-frame update

### Decision

Add two runtime-only fields to `EnvironmentLayer` (`world/Entity.fs`, alongside `mutable State`):

```fsharp
mutable Wanted : bool                 // derived desired residency for this frame
mutable ProximityDwellSeconds : float32 // accumulated outside-unload-margin time
```

They are initialized from authored settings by
`EnvironmentLayer.initialWanted` (`Manual b -> b`, `Proximity _ -> false` because Proximity loads only
around a bound player) and reset to zero dwell whenever a layer is installed, occupied, replaced or
reset. They are never captured into `LayerTemplate`, staging, scenarios or project files; zone
capture/restore normalizes them on rebuild.

`Zone.updateStreaming (assets) (streaming: bool) (playerPosition: Vector3) (dt: float32) zone`:
- indexed loop over live layers, no allocations;
- for each layer compute `(wanted, dwell)`:
  - `Manual b` → `(b, 0)`;
  - `Proximity p` → if not `streaming` (no bound player) then `(false, 0)`; else look up the source asset:
    - known asset with `Some bounds` → `pLayer = worldBounds layer asset`, `d2 = distanceSquaredToBounds playerPosition pLayer`, then `stepProximity p d2 layer.Wanted layer.ProximityDwellSeconds dt`;
    - unknown asset or `None` bounds → `(true, 0)` so reconciliation reports the source failure when wanted rather than silently never loading or always loading;
- write back only when `Wanted`/dwell changes; track `wantedChanged`; call the existing private
  `bumpLayersRevision` once if any layer's `Wanted` flipped (so `refreshPinned` rebuilds). Dwell-only
  changes do not bump the revision.

`GameplayState.updateLayerStreaming (shared) (state) (dt)` resolves the active zone's context:
`streaming = the zone has an alive bound player` (`zone.Player` handle alive), in edit and play
alike; `playerPosition = that actor's State.Base.Transform.Position`; otherwise `streaming = false`. It then
calls `Zone.updateStreaming`. It is invoked from `GameplayScreen.update` immediately after
`Editor.update`, before `refreshPinned`, `Assets.pump` and `Zone.reconcileLayers`, so a wanted-bit
change affects pins and reconcile in the same frame. Zone activation (`swapZone`) and
`reconcileZoneLayers` evaluate streaming for the zone being activated before requesting/reconciling
it, preventing stale incoming proximity wanted-bits from issuing out-of-range requests.

### Rationale

Storing derived wanted state on the layer keeps existing indexed loops and the `LayersRevision` pin
cache intact, matches the project's data-oriented struct style, and avoids a second parallel array to
keep indexed alongside layer insertions/removals. One value-typed distance/proximity step per layer
per frame is allocation-free. Evaluating only the active zone implements the clarified active-zone
scope; editing mode reflects the live scene unchanged, and with no bound player Proximity layers stay
unloaded.

### Alternatives considered

- **A separate `GameplayState` wanted array indexed by layer id.** Rejected: must be kept in sync
  across add/remove/insert/undo/reset and complicates staging/zone capture; inline fields are simpler.
- **A new `LayerState` case (e.g. `ProximityUnloaded`).** Rejected: `LayerState` is actual residency;
  authored mode and runtime wanted are orthogonal to it. Keeping `Unloaded` as the resting state
  preserves all animation/batch/reconcile paths and the `Unloaded (proximity)` readout comes from
  mode + `Wanted`.
- **Evaluate in `Editor.update` or `Zone.reconcileLayers`.** Rejected: `Zone.reconcileLayers` is the
  asset/manifest reconciliation layer and should consume `Wanted`, not decide player proximity;
  `GameplayScreen.update` is the existing place where frame time and active-zone orchestration live.
- **Compute proximity only when the player moves.** Not needed: per-frame loop is tiny, and the dwell
  timer must advance while the player stands still outside the region.

## D4 — Residency orchestration: wanted replaces loaded everywhere

### Decision

Every existing `Settings.Loaded` decision becomes a runtime `Wanted` decision:

- `Zone.reconcileLayerAt` first branch becomes `if not layer.Wanted then` teardown/rest; otherwise the
  existing asset-driven logic runs.
- Explicit requests in `Zone.installLayerWith`, `Zone.occupyZoneWith`, `Zone.replaceLayerWith` gate
  on the normalized layer's `Wanted`.
- `GameplayState.requestZoneLayers` requests only `Wanted` layers.
- `GameplayState.refreshPinned` builds the active pin set from `Wanted` layers only.
- `GameplayState.addLayerInternal` pins the active zone's `Wanted` sources plus the incoming layer
  when its normalized `Wanted` is true.
- `GameplayState.applyStaging` and `replaceZones` pin/install using `EnvironmentLayer.initialWanted`
  for incoming templates/layers; `Zone` installation normalizes runtime fields.
- `Zone.setLayerSettings` updates `Wanted` for Manual (`Manual b -> b`), sets
  dwell to zero on mode change, and bumps `LayersRevision` when `Streaming` changes (including
  proximity settings), preserving the existing no-bump behaviour for visibility/collision-only edits.

Active-zone scope remains: inactive-zone layers are not requested, pinned or streamed; when a zone
becomes active, its streaming is evaluated and the normal request/pin/reconcile path runs. Shared
sources are protected while any wanted layer of the active zone references them; non-wanted sources
become eligible for existing LRU eviction. All wanted layers stay protected over budget — the engine
does not cap/rank/refuse; budget overruns are an authoring responsibility.

### Rationale

This is precisely the "toggle loaded automatically" model the user described: `Zone.reconcileLayerAt`
and the asset manager need no new lifecycle, only a derived intent bit. Lazy eviction, late-load
suppression, sharing, and exact teardown already exist and are covered by feature 117 tests.

### Alternatives considered

- **Call `Assets.requestEnvironment` / release directly from proximity code.** Rejected: bypasses
  queue pinning, revision checks, shared-source protection and budget eviction; duplicates lifecycle.
- **Give Proximity layers their own manager/cache path.** Rejected: violates shared-source reuse and
  existing asset budget semantics.
- **Unload eagerly on leaving the region.** Rejected: loses cached re-entry and contradicts the lazy
  eviction model of specs 114/117.
- **Cap or prioritise the wanted proximity set over budget.** Rejected by clarification: exceeding
  the budget is an authoring choice; all wanted layers remain protected.

## D5 — Proximity math, hysteresis, dwell and readouts

### Decision

Pure helpers on `EnvironmentLayer`:

```fsharp
distanceSquaredToBounds point bounds =
    let cx = clamp point.X bounds.Min.X bounds.Max.X
    let cy = clamp point.Y bounds.Min.Y bounds.Max.Y
    let cz = clamp point.Z bounds.Min.Z bounds.Max.Z
    let dx = point.X - cx
    let dy = point.Y - cy
    let dz = point.Z - cz
    dx*dx + dy*dy + dz*dz

stepProximity settings distanceSquared wasWanted dwell dt =
    let load = settings.LoadDistance * settings.LoadDistance
    let unload = settings.UnloadDistance * settings.UnloadDistance
    if distanceSquared <= load then (true, 0.0f)
    elif wasWanted && distanceSquared <= unload then (true, 0.0f)
    elif wasWanted then
        let next = dwell + dt
        if next >= settings.DwellSeconds then (false, 0.0f) else (true, next)
    else (false, 0.0f)
```

Thus a player inside the AABB has distance zero, loads remain wanted while leaving up to the unload
margin, and unload only after staying outside for the full dwell. `DwellSeconds = 0` unloads on the
first evaluation outside the unload margin. Re-entering within the unload margin resets the timer.
`UnloadDistance >= LoadDistance` validation guarantees the hysteresis band.

Readout rules (`EnvironmentLayer.stateLabel`):

| Condition | Label |
| --- | --- |
| `Streaming = Manual false` | `Unloaded (disabled)` |
| `Streaming = Proximity _` and `not Wanted` | `Unloaded (proximity)` |
| otherwise `State = Active` | `Resident` |
| otherwise `State = Unloaded` | `Unloaded` |
| otherwise `State = Loading` | `Loading` |
| otherwise `State = Failed reason` | `Failed: <reason>` |
| otherwise `State = Incompatible reason` | `Incompatible: <reason>` |

`unloadedCount` counts layers with `not Wanted` (Manual disabled + Proximity out of range).
`zoneStatus` skips layers with `not Wanted` (so out-of-range proximity layers do not make a zone
report Loading/Unloaded and do not report failures), and reports failures only for wanted layers.
Existing `Editor.drawEnvironment` count suffix and Outliner markers inherit these rules.

### Rationale

3D point-to-AABB distance was clarified and handles multi-floor rooms naturally; squared distance
avoids `sqrt`. Hysteresis/dwell prevents boundary churn without a new state machine. The readout
keeps feature 117's "Unloaded (disabled)" for authored manual disabling and gives proximity its own
distinct idle label.

### Alternatives considered

- **2D horizontal distance.** Rejected: vertically adjacent rooms would incorrectly trigger each
  other.
- **Distance from AABB centre.** Rejected: over-scales large rooms and ignores shape.
- **Distance to capsule/bounds of player.** Deferred; player actor world position is the clarified
  anchor and is sufficient for a point-character game; capsule distance can be revisited if needed.

## D6 — Editor, selection gates, MCP and undo

### Decision

- **Inspector** (`editor/Inspector.fs`): replace the Loaded checkbox with a `Streaming` combo
  (`Manual`, `Proximity`) using the existing `beginCombo`/`selectable` scaffold. On a
  change call `Selection.setLayerSettings` with the destination-default payload from D1. When
  `Manual`, show the `Loaded` checkbox; when `Proximity`, show `Load distance`, `Unload distance`,
  and `Dwell seconds` drag fields committed on `isItemDeactivatedAfterEdit` through the same setter.
  The existing state line uses `stateLabel`.
- **Selection** (`editor/Selection.fs`): `setLayerSettings` validates a `Proximity` payload with
  `EnvironmentLayer.validateProximity` before committing, reporting the refusal and leaving state/
  history unchanged. Part-edit gates use the layer's `Wanted` in place of `Settings.Loaded`; the
  existing "unloaded; load it first" diagnostic remains for Manual-disabled/not-wanted parts.
- **Outliner** (`editor/Outliner.fs`): uses `stateLabel` (including `Unloaded (proximity)`); part
  rows use `beginDisabled(not layer.Wanted)`.
- **Undo/Spawning** (`state/Undo.fs`, `editor/Spawning.fs`): stale part selections and duplicate
  gates use `not layer.Wanted`.
- **MCP** (`mcp/Tools.fs`): `layerJson` replaces `loaded` derived from settings with
  `"streaming": "Manual"|"Proximity"`, `"loaded": jbool layer.Wanted`, and a
  `"proximity"` object `{loadDistance, unloadDistance, dwellSeconds}` or null. Part-edit refusal
  uses `layer.Wanted`. No new MCP mutation tool or argument schema is added.
- Undo/redo: `LayerSettingsSet` already carries `Before`/`After : LayerSettings`, so mode switches,
  Manual toggles and proximity edits each commit one undoable step; applying `Zone.setLayerSettings`
  updates runtime `Wanted` for Manual and resets dwell on mode change, and the next frame
  reconciles. Proximity settings changes take effect on the next streaming evaluation.

### Rationale

The existing combo, undo, diagnostic and selection patterns cover all new UI without new abstractions.
Validating at the editor write path prevents invalid geometry thresholds from reaching authored state,
undo or persistence; decoding also validates (D7) so a malformed file cannot introduce one.

### Alternatives considered

- **Free-form text fields for proximity values.** Rejected: `dragFloat` is the established numeric
  editor pattern and keeps bounds/formatting consistent.
- **Auto-derive Manual loaded from current residency when switching modes.** Rejected by clarification:
  switching to Manual must author its own default, not sample runtime state.
- **A new MCP tool for streaming settings.** Rejected: spec assumption says no new mutation surface;
  the layer readout mirrors editor state.

## D7 — Staging, scenarios and Project format

### Decision

- `LayerTemplate`/`ZoneStaging`/`ScenarioZone` shapes stay unchanged; they already carry
  `Settings : LayerSettings` and therefore preserve the streaming mode + payload. Runtime `Wanted`/
  dwell fields are not part of templates or captures, and all zone install/occupy/replace/reset
  paths re-normalize them from settings.
- `Project.fs` replaces the `LayerSettingsDto.Loaded : bool option` field with:

```fsharp
[<SymbolicExpansion>]
type LayerProximityDto =
    { LoadDistance : float32
      UnloadDistance : float32
      DwellSeconds : float32 }

type LayerStreamingDto =
    | Manual of Loaded : bool
    | Proximity of Proximity : LayerProximityDto

[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreamingDto }
```

  Conversion maps directly between `LayerSettings` and the DTO; decoding validates proximity values
  and raises on invalid data so the existing startup error path reports a malformed project.
- Bump `projectVersion` to 3. `ofProject` accepts version 1 (existing legacy single-environment
  template migration, which uses `defaultLayerSettings` = Manual loaded) or 3; no version-2
  `Loaded` compatibility is retained (no projects exist).
- The local untracked `project.manifest` may no longer parse; it is regenerated on the next save.

### Rationale

The DU mirrors the authored model exactly and avoids the optional-field complexity of spec 117.
Version 3 marks the breaking schema replacement; keeping version 1 template support costs nothing
and preserves existing tests of that unrelated migration.

### Alternatives considered

- **Keep `Loaded : bool option` beside a `Streaming` optional field.** Rejected: user ruled out
  legacy migration; dual fields create ambiguity.
- **Keep projectVersion 2.** Rejected: the required `Streaming` shape is incompatible with prior v2
  layer settings; a version bump makes the break explicit.
- **Persist runtime `Wanted`.** Rejected: runtime-derived state must not round-trip; loading a project
  re-evaluates proximity from the active player/editor context.

## D8 — Test seams, allocation and scope boundaries

### Decision

- Add `GltfTests` for JSON-only bounds: node translation/rotation/scale, instancing, unreferenced
  meshes ignored, missing/invalid accessor min/max, node matrix/cycle rejection.
- Update `TestSupport` asset/environment fixtures with `LocalBounds` and layer builders with
  `Wanted`/dwell; add convenience fixtures for a spatial environment with known bounds.
- Extend `EnvironmentLayerTests` for validation/defaults, world bounds with placement/orientation,
  squared point-to-AABB distance (inside, face, corner, far), `stepProximity` truth table/hysteresis/
  dwell, readout labels and status/unloaded-count filtering.
- Extend `GameplayStateTests` for update pass loading/unloading/dwell, boundary chatter, missing
  player/unloaded and edit/play invariance, active-zone-only and zone-switch evaluation, shared sources, over-budget
  protection, invalid/missing bounds failure when wanted, and zero-allocation steady state over 600
  frames.
- Update existing spec 117 tests from `Settings.Loaded` to `Manual loaded`; `SelectionTests` for
  mode-switch undo/redo, defaults and validation; `ProjectTests` for v3 round-trip and removal of
  legacy `Loaded` cases; `ScenarioTests`/`ScenarioForkTests` for mixed mode preservation;
  `McpTests` for streaming JSON/refusals; `ViewportTests`/`EnvironmentBatchTests` for unloaded
  proximity exclusion/restoration.
- Out of scope explicitly: movement gating/collision proxies, trigger/cue layer ops, neighbour
  prefetch, per-part bounds, Jolt queries for streaming, MCP mutation tools, legacy project
  migration, and runtime budget enforcement/capping.

### Rationale

The existing headless fixtures exercise real `Zone`/`GameplayState` code paths without GPU; adding
only bounds/proximity fixtures keeps the suite deterministic and directly maps each functional
requirement and success criterion to assertions.

### Alternatives considered

- **GPU/editor integration tests only.** Rejected: the suite is headless and deterministic; manual
  editor checks cover the interaction shell.
- **A new dedicated test file/module for streaming.** Rejected: the 17-layer and fixture patterns
  already live in `GameplayStateTests`/`EnvironmentLayerTests`; adding sections there avoids
  compile-order noise and keeps related assertions near existing residency tests.
