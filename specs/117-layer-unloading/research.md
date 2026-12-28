# Research: Environment layer unloading

**Feature**: `117-layer-unloading` | **Date**: 2026-12-27

## D1 — Authored `Loaded` setting and unloaded representation

### Decision

Add one field to the existing `LayerSettings` struct (`world/Entity.fs`):

```fsharp
[<Struct>]
type LayerSettings =
    { Visible : bool      // render, viewport selection and rendering/culling part statistics
      Collision : bool    // physics bodies exist for the layer's active parts
      Locked : bool       // editor gate: edits/removal blocked until unlocked
      Loaded : bool }     // authored residency intent: request/pin and attach parts

let defaultLayerSettings : LayerSettings =
    { Visible = true; Collision = true; Locked = false; Loaded = true }
```

No new `LayerState` case is added. An intentionally unloaded layer keeps
`Settings.Loaded = false` and rests at `State = Unloaded`. The per-layer readout is produced by a
pure helper `EnvironmentLayer.stateLabel` which returns `"Unloaded (disabled)"` when `Loaded` is
false and otherwise the existing mapping (`Resident`/`Unloaded`/`Loading`/`Failed: reason`/
`Incompatible: reason`).

`Zone.reconcileLayerAt` clears a layer's `Failed`/`Incompatible`/`Loading` state to `Unloaded` when
it becomes disabled; re-enabling re-derives it through the normal path (revalidation/reload).

### Rationale

The reference already separates *intent* (`Settings`) from *actual residency* (`State`). Adding the
intent as a fourth bool keeps `[<Struct>]`, leaves every existing exhaustive `match` on
`LayerState` unchanged, and lets the status projection read the setting directly from the layer
value. "Unloaded (disabled)" is the clarified readout wording; keeping plain `Unloaded` as the
transient/unexpected state preserves the existing vocabulary.

### Alternatives considered

- **A separate state case (e.g. `Dormant`) on `LayerState`.** Rejected: it encodes authored intent in the runtime state
  projection, requires touching every state match (`zoneStatus`, inspector/outliner readouts, MCP
  state name) and creates two representations of "disabled" that must agree. A settings flag is
  already carried by the layer and its staging/DTO paths.
- **Reusing `Visible = false`.** Rejected: hidden loaded layers must stay loaded, resident and
  collidable (spec 114 FR-004/FR-010); also fail the FR-012/SC-009 independence.
- **A separate runtime "wanted" field independent of authored settings.** Deferred: step 1 is the
  authored control. Keeping the desired-ness check as `layer.Settings.Loaded` now means step 2
  (cue/trigger activation) can later derive `wanted` from the authored default plus a runtime
  override without changing the reconcile/pin/request lifecycle.

## D2 — Reconciliation unloaded-layer branch and re-enable path

### Decision

At the top of `Zone.reconcileLayerAt` (`world/Zone.fs`), before any asset lookup:

```fsharp
if not layer.Settings.Loaded then
    // intentionally unloaded: no request, no diagnostic, no attachments
    if layer.State = Active then
        do destroyLayerParts zone world layer
        do EnvironmentBatch.reset zone.Batch
    if layer.State <> Unloaded then
        layer <- { layer with State = Unloaded }
        zone.Layers.[index] <- layer
else
    // existing residency-driven reconcile, unchanged
```

- `destroyLayerParts` already destroys bodies (`destroyBody`/`BodyToEntity` removal) and clears
  `Physics`/`Renderer` attachments via `clearPartAttachments`, leaving the `Parts` slot map intact.
  This is the same teardown the eviction path uses today.
- `SourceRevision`, parts, identity, `PartEpoch`, placement and settings are retained.
- Re-enabling falls into the unchanged reconcile: if the source is resident, a linked layer whose
  parts already exist from the same revision skips rematerialisation and just re-attaches; an
  editable layer revalidates (because `State <> Active`) and re-attaches; if the source was
  evicted/changed, the normal rematerialise/request path runs. No special-case restore is needed.
- While disabled, the layer never reaches `attachLayerParts`, so an in-flight load that lands in the
  cache cannot create late geometry. Because the source stays cached (lazy clarification), a later
  re-enable can attach in one frame without decoding. No queue withdrawal is required.
- `Zone.setLayerSettings` bumps `LayersRevision` when `Loaded` changes (only that change affects the
  pin set). The active-zone frame order in `screen/GameplayScreen.fs` is `Editor.update` (command
  applied) → `refreshPinned` → `Assets.pump` → `Zone.reconcileLayers`, so the toggle's effect is
  reflected in the next `gather`/draw of the same update; `SC-001` (next frame) is satisfied.
- `Zone.setLayerSettings` does not itself reconcile; the active-zone pass (and
  `GameplayState.reconcileZoneLayers` after edits) owns the transition and the named diagnostics.

### Rationale

Every required transition is already tested through eviction recovery; the unloaded-layer branch only
chooses the resting state and prevents the auto-request. Keeping the branch before the asset lookup
also ensures an unloaded layer with an unknown/missing source reports no failure (clarification 2).

### Alternatives considered

- **An "unloaded" path in `Assets`/`AssetLoad` (withdraw/cancel in-flight).** Rejected: the lazy
  clarification wants the source to remain cached where the budget allows; an in-flight load landing
  resident is desirable for snappy re-enable, and the layer never attaches while disabled.
- **Reconciling inside `Zone.setLayerSettings`.** Rejected: `Zone.setLayerSettings` has no zone name,
  so failure diagnostics on re-enable would be lost; the existing per-frame/active reconcile already
  follows edits in the same frame with the correct zone name.
- **Re-materialising linked parts on every re-enable.** Rejected: unnecessary churn; the existing
  revision check already reuses materialised parts and handles changed sources.

## D3 — Residency orchestration: requests, pins, lazy eviction and shared sources

### Decision

Filter every request and pin site on `Settings.Loaded`:

- `world/Zone.fs`: `installLayerWith`, `occupyZoneWith`, `replaceLayerWith` gate their explicit
  `Assets.requestEnvironment`; `reconcileLayerAt`'s unloaded-layer branch skips its own request.
- `state/GameplayState.fs`:
  - `requestZoneLayers` requests only loaded layers.
  - `refreshPinned` builds the active pin set from loaded layers only.
  - `addLayerInternal` pins the active zone's loaded layers plus the incoming layer when it is loaded.
  - `applyStaging` pins only loaded incoming active-zone templates.
  - `replaceZones` pins only loaded layers of the incoming active zone.
- `world/Assets.fs` / `world/AssetLoad.fs`: **no change**. Unloading merely narrows `PinnedIds`;
  `Assets.setPinned` mirrors to the queue and `evictOverBudget` runs on pin changes, reclaiming
  unpinned residents only when `ResidentBytes > EnvironmentBudgetBytes`. Under budget the source
  stays cached, giving the snappy re-enable (SC-010).
- `GameplayState.referencedSources` / `releaseUnreferenced` stay as they are: they exist for
  deletion/staging/zone-removal reference reassessment, not layer toggles. An unloaded layer remains
  a "reference" for those operations, which never causes an eager free on the toggle; eviction is
  controlled by the pin set. On explicit layer/zone removal the existing release rule applies.
- Shared-source safety: a source is protected if **any** loaded layer references it in the active
  zone (pin set is distinct ids). A source referenced only by unloaded layers is unpinned and
  eligible for LRU eviction. Toggling one layer never destroys another layer's bodies/renderers.

### Rationale

The pin set is the existing single protection mechanism; narrowing it plus stopping requests is
the minimal change that satisfies FR-004/FR-011/FR-013 and the lazy-eviction clarification. No new
synchronisation or loader feature is needed.

### Alternatives considered

- **Eager `releaseEnvironment` on toggle.** Rejected by clarification 1 (lazy, snappy re-enable).
- **Changing `referencedSources` to ignore unloaded layers.** Rejected: it would turn the toggle's
  neighbouring delete/staging paths into eager releases, contrary to the lazy clarification, while
  adding no protection (pins already exclude unloaded-only sources).
- **Adding a per-source reference count.** Rejected as unnecessary: pins already express "needed
  now"; LRU handles the rest.

## D4 — Editor gates, selections and MCP parity

### Decision

- **Inspector** (`editor/Inspector.fs`): add a `Loaded` checkbox next to `Visible`/`Collision`
  inside the existing `beginDisabled(layer.Settings.Locked)` block; it commits a `LayerSettingsSet`
  through `Selection.setLayerSettings`. State text uses `EnvironmentLayer.stateLabel layer`.
- **Lock** (`editor/Selection.fs`): the unlock exception in `setLayerSettings` adds
  `settings.Loaded = layer.Settings.Loaded`; a locked layer refuses any settings change, including
  `Loaded`.
- **Part-edit gate** (`editor/Selection.fs`): `partEditAllowed`/`partEditAllowedQuiet` refuse a part
  whose owning layer has `Settings.Loaded = false` (diagnostic after the existing linked/locked
  checks: `"part edit refused: layer '<name>' is unloaded; load it first"`). `makeLayerEditable`'s
  existing `State = Active` requirement and `resetLayer`'s resident requirement remain unchanged.
- **Stale part selection** (`editor/Selection.fs` and `state/Undo.fs`): both `dropStale*` helpers
  drop a `Part` selection when the owning layer is no longer alive **or** is intentionally unloaded
  (`Zone.tryLayerForPart` → `Settings.Loaded = false`). Layer selection is preserved. This runs
  after command apply/undo, so both the commit and undo/redo take the same path.
- **Outliner** (`editor/Outliner.fs`): use `EnvironmentLayer.stateLabel` for the layer state text;
  when a layer is unloaded, render its part rows disabled so they cannot be selected/edited from
  the tree (the layer row, its Hide/Show and Select Layer controls remain available).
- **MCP** (`mcp/Tools.fs`): add `"loaded", jbool layer.Settings.Loaded` to `layerJson` and mirror
  the unloaded-layer refusal in `partEditRefusal` (same order/message family as Selection). No new
  MCP tool.
- **Command/undo**: `Command.LayerSettingsSet` already carries whole before/after `LayerSettings`,
  so undo/redo needs no new case; `Zone.setLayerSettings` bumps `LayersRevision` on the change.

### Rationale

The settings/command pipeline already gives undo, lock and persistence for free; the only new
user-facing gate is part editing/selection of a disabled layer (FR-007). MCP stays consistent with
Selection. The Outliner disabling of part rows prevents a non-viewport selection path from
bypassing the rule.

### Alternatives considered

- **Adding a new command for load state.** Rejected: `LayerSettingsSet` already records the whole
  settings value and is undoable; a new case would duplicate apply/undo logic.
- **Dropping layer selection on unload.** Rejected: FR-007 requires the layer remain selectable and
  its layer-level details editable.
- **Requiring `State = Active` for part editing.** Rejected as scope creep: existing resident/
  evicted editing behaviour is left alone; the feature adds only the intentional-unloaded refusal.

## D5 — Readout and aggregate status

### Decision

- `EnvironmentLayer.stateLabel (layer) : string`:
  - `Settings.Loaded = false` → `"Unloaded (disabled)"`;
  - otherwise `Active → "Resident"`, `Unloaded → "Unloaded"`, `Loading → "Loading"`,
    `Failed r → "Failed: " + r`, `Incompatible r → "Incompatible: " + r`.
  Both Inspector and Outliner call it.
- `EnvironmentLayer.zoneStatus (zoneName) (layers) (count) : ZoneEnvironmentStatus` is unchanged in
  type and signature; it skips layers whose `Settings.Loaded = false` in every branch (no
  loading/unloaded/failure contribution). `Active`/loading/unloaded/failed rules for loaded layers
  are unchanged.
- New pure `EnvironmentLayer.unloadedCount (layers) (count) : int` counts live layers with
  `Settings.Loaded = false`; `Zone.unloadedLayerCount zone` wraps it for the zone.
- `Inspector.drawEnvironment` appends `" (N unloaded)"` to the status line when `N > 0` (all
  statuses, including Failed's first line). `Outliner` zone markers continue to reflect
  `Zone.environmentStatus` (disabled layers do not change the marker); the layer rows show the
  shared label.
- Status remains report-only; no waits/halts are introduced.

### Rationale

Matches clarified wording and SC-011/SC-012 without changing the existing status type consumers'
contracts. A count helper composes cleanly with the untouched `ZoneEnvironmentStatus` union.

### Alternatives considered

- **A new aggregate status (e.g. `EnvironmentDormant`/`PartiallyLoaded`).** Rejected by clarification 4: show the
  loaded-layer status plus the count.
- **Changing `zoneStatus` to return a record with the count.** Rejected for minimal churn: keep the
  union signature and add a separate pure count helper; callers compose them.

## D6 — Staging, persistence and legacy default

### Decision

- `Project.LayerSettingsDto` gains `Loaded : bool option`.
  - `toLayerSettingsDto`: `Loaded = Some s.Loaded`.
  - `ofLayerSettingsDto`: `Loaded = defaultArg s.Loaded true`.
- `Project.projectVersion` stays `2`. Spec 112 added optional sky fields without a version bump;
  this follows the same precedent. Version-1 legacy migration builds `defaultLayerSettings`
  (`Loaded = true`).
- `LayerTemplate`/`ZoneStaging`, `ScenarioZone.capture`, `applyStaging`, `installLayerWith`,
  `occupyZoneWith`, `buildResetLayer`, `layerTemplateOf` and `ZoneContents` all copy
  `LayerSettings`/`EnvironmentLayer` values already; no shape changes are needed.
- Verified by probe against `Prime 11.5.2`: deserialising `[[Visible True] [Locked False]]` into a
  record with an extra `Loaded : bool` yields `Loaded = false`, while `Loaded : bool option` yields
  `None`. Therefore the option form is required to default old projects to loaded; a plain `bool`
  field would silently migrate old layers to unloaded.

### Rationale

Optional-field DTOs are established in this codebase (`SkydomeDto`, `ActorDto.Physics`) and keep
existing s-syntax files readable without a format migration. The field name mirrors the domain
intent; the option only exists at the serialization boundary.

### Alternatives considered

- **`Unloaded : bool` in the DTO with `not` mapping.** Works with Prime's `false` default but
  introduces an inverse name that must be remembered in every conversion; rejected for clarity.
- **Bumping the project version to 3.** Rejected: no breaking shape change; would require widening
  `ofProject`'s accepted versions and adds churn for no compatibility benefit.
- **A hand-written s-syntax string note.** Rejected: `scvalue`/DTO options already handle it.

## D7 — Headless verification seams and scope boundaries

### Decision

Tests use the existing headless fixtures; `Zone.setLayerSettings` updates the setting and bumps
revision, and tests call `Zone.reconcileLayers` / `GameplayState.reconcileZoneLayers` to observe the
lifecycle (matching `screen/GameplayScreen.fs`, which calls `refreshPinned`, `Assets.pump` and
`reconcileLayers` after `Editor.update` each frame). Planned headless coverage:

| Test file | Coverage (FR/SC) |
|---|---|
| `EnvironmentLayerTests.fs` | `zoneStatus` ignores disabled layers in every state; `unloadedCount`; `stateLabel` truth table (FR-008/FR-009, SC-012) |
| `GameplayStateTests.fs` | Toggling off tears down parts/bodies/batch and excludes source from pins/requests; zone Ready and count; lazy cache retention; cached re-enable attaches without reload; over-budget eviction while unloaded and async reload; toggle while loading leaves layer unloaded and no late geometry (10/10 trials); unknown/missing/failed source stays silent while unloaded and surfaces on load; shared source with a loaded layer stays pinned through 20 zone switches; switch/staging/fork pin filtering; zero requests for unloaded layers over 600 frames; same 17-layer allocation test with a mixed set (FR-003–FR-006, FR-008, FR-011–FR-014, SC-001/002/006–010) |
| `SelectionTests.fs` | Locked refusal and unlock; one undo step; undo/redo restores loader effects; part selection dropped, layer selection kept; part edit refusal; layer-level rename/placement/settings edits still commit while unloaded under lock rules (FR-002/FR-007, SC-005) |
| `ZoneTests.fs` | Direct `Zone.setLayerSettings`/`reconcileLayers` unloaded-layer teardown + re-enable with parts/placement/settings; `unloadedLayerCount`; capture/occupy round trip (FR-005/007/010) |
| `ProjectTests.fs` | `Loaded` round-trips both values in a 17-layer zone mixing loaded/unloaded; a legacy layer-settings DTO without `Loaded` decodes to loaded; v1 defaults loaded; save/reopen round-trip preserves it (FR-010, SC-004) |
| `ScenarioTests.fs` / `ScenarioForkTests.fs` | Capture/fork/restage install unloaded layers unloaded; no duplicates (FR-010) |
| `EnvironmentBatchTests.fs` / `ViewportTests.fs` | Unloaded layer contributes zero eligible/retained/draw/instances; re-enable restores; `Viewport.pick` and markers skip an unloaded layer and include it again on re-enable (FR-003/FR-014, SC-001) |
| `McpTests.fs` | Layer JSON exposes `loaded`; part edits refused for an unloaded layer |

Out of scope (per spec assumptions): trigger/cue/proximity activation, prefetch policy, transition
waits, eager source release, project version bump, new MCP tools, and any change to `Assets` /
`AssetLoad` or the asset thread model.
