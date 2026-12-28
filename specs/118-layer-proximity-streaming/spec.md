# Feature Specification: Layer proximity streaming

**Feature Branch**: `118-layer-proximity-streaming`

**Created**: 2026-12-28

**Status**: Draft

**Input**: User description: "Replace the layer loaded flag with authored streaming modes — Manual (the editor toggle) and Proximity (automatically load and unload as the player explores, using the layer's bounding box)."

## Clarifications

### Session 2026-12-28

- Q: How should the layer streaming modes be modelled? → A: Replace the single loaded flag with two mutually exclusive modes: Manual (which carries the loaded boolean) and Proximity (which carries the proximity settings).
- Q: What is the reference shape for proximity? → A: The layer's world-space axis-aligned bounding box (AABB), derived from the source asset's geometry bounds including node transforms and transformed by the layer placement. Those bounds must be available before the asset is loaded; the physics world is not used as the source.
- Q: Is migration from the existing loaded flag required? → A: No. No projects exist yet; the old loaded flag is replaced rather than kept alongside the new modes.
- Q: When the player reaches a Proximity layer before its asynchronous load completes, should gameplay continue or block? → A: Continue without gating; reaching an unloaded layer is an authoring failure, not something the engine compensates for with waits or placeholder collision.
- Q: Should Manual layers in inactive zones stay protected, or is residency protection active-zone scoped? → A: Active-zone scoped; only the active zone's wanted layers are requested and protected, while inactive-zone layers are eligible for normal eviction and reconcile when their zone becomes active.
- Q: Should Proximity be allowed on Editable layers, and what defines their region? → A: Allowed on all layers; the region is always the source asset bounds transformed by the layer placement, so local part edits do not change it.
- Q: When the active zone's combined wanted layers exceed the residency budget, should the engine cap or rank them? → A: Protect all wanted layers; exceeding the budget is an authoring responsibility, not something the engine prevents. Least-recently-used eviction only works on undesired layers, and Proximity does not cap or rank them.
- Q: How is the player-to-layer proximity distance measured? → A: 3D Euclidean distance from the player actor's world position to the closest point on the layer AABB; a player inside the box has distance zero.
- Q: Should editing mode force Proximity layers loaded? → A: No. Switching between editing and playing does not change streaming state: the editor reflects the live scene as-is. Proximity evaluation depends only on the active zone's bound player, in edit and play alike.
- Q: What happens to Proximity layers when no player is bound? → A: They are unwanted and remain unloaded. Proximity layers load only when a live player is bound in the active zone and the proximity decision wants them.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Choose a layer's streaming mode (Priority: P1)

A designer has a school zone with a large exterior and several room layers. They leave the exterior Manual with loaded enabled so it is always resident while the zone is active, leave some layers Manual so they can toggle them by hand while authoring, and mark the rooms Proximity so they load and unload as the player explores.

**Why this priority**: This is the core authoring model. Without mutually exclusive modes and their settings, proximity streaming has nothing to drive it and the old loaded toggle cannot express always-resident layers.

**Independent Test**: On a zone with several layers, switch each layer between the two modes, verify the controls and carried settings change accordingly, make an invalid proximity edit and verify it is refused, and undo and redo each change.

**Acceptance Scenarios**:

1. **Given** a layer with a streaming mode, **When** the designer selects Manual or Proximity, **Then** the layer carries only that mode's settings: Manual carries the loaded boolean, and Proximity carries its load/unload margins and dwell time.
2. **Given** a Manual layer, **When** the designer changes its loaded setting, **Then** the change is one undoable and redoable step, and Proximity layers expose no separate loaded toggle.
3. **Given** a Proximity layer, **When** the designer supplies a negative margin, a non-finite value, or an unload margin smaller than the load margin, **Then** the edit is refused and the prior settings remain.
4. **Given** a newly added layer, **When** it is created, **Then** it defaults to Manual with loaded enabled.
5. **Given** an existing Proximity layer, **When** the designer switches it to Manual, **Then** Manual defaults to loaded enabled rather than being derived from the layer's runtime residency, and switching away from a mode discards the previous mode's payload.

---

### User Story 2 - Stream layers as the player explores (Priority: P1)

A player walks through the school rooms. Rooms near the player load automatically; rooms the player has left detach their geometry and collision and become eligible for reuse or eviction. Re-entering a room restores it quickly when its source is still cached.

**Why this priority**: This is the user-visible value: exploring a large collection of layers without manually toggling them and without keeping every room resident.

**Independent Test**: Place several Proximity layers at different locations in one zone, move the player through their vicinity, and observe requests, residency, geometry, collision and picking change without any manual toggle or blocking frame.

**Acceptance Scenarios**:

1. **Given** a Proximity layer outside its load margin, **When** the zone is active in play, **Then** its source is not requested or held as required, it renders no geometry, offers no collision or viewport picking, and its editor readout shows it as unloaded by proximity.
2. **Given** a Proximity layer outside its load margin, **When** the player comes within its load margin, **Then** the layer is requested asynchronously; when ready, its geometry, collision and picking appear exactly once with no stale parts.
3. **Given** a wanted Proximity layer becomes resident, **When** the player leaves beyond its unload margin and remains outside for its dwell time, **Then** its geometry, collision and picking disappear on the next frame and its source becomes eligible for the existing budget-driven eviction without being freed eagerly.
4. **Given** a Proximity layer whose source is still cached, **When** the player re-enters its load margin, **Then** the layer is restored within the next rendered frame without re-reading storage; after eviction it loads asynchronously and restores normally.
5. **Given** a player moving back and forth across a Proximity boundary, **When** the player stays between the load and unload margins, **Then** the layer does not repeatedly start and stop loading or unload before the dwell time expires.
6. **Given** a Proximity layer is still loading, **When** the player leaves its region, **Then** the layer remains unloaded when that load completes and no late geometry appears; re-entering before completion does not create duplicate geometry or leave the layer stuck loading.
7. **Given** the player is inside a Proximity layer's bounds, **When** any margin is considered, **Then** the layer always remains wanted.

---

### User Story 3 - Preserve manual behaviour and residency (Priority: P2)

A designer keeps a large exterior Manual with loaded enabled so it is always loaded while its zone is active, and keeps a few hand-controlled layers Manual. Shared sources remain protected while any wanted layer of the active zone needs them, and the editor clearly distinguishes author-disabled, proximity-unloaded and resident states.

**Why this priority**: Proximity streaming must not regress the existing residency behaviour or make shared scenery disappear because another layer left its region.

**Independent Test**: Combine Manual and Proximity layers sharing sources; move the player away and back, toggle Manual layers, hide layers and inspect the readouts and residency behaviour.

**Acceptance Scenarios**:

1. **Given** a Manual layer with loaded enabled, **When** the player is anywhere in the zone, **Then** the layer remains wanted and resident and is not unloaded by proximity.
2. **Given** a Manual layer with loaded disabled, **When** it is read and rendered, **Then** it behaves as in feature 117: no request, no geometry, no collision, no picking, and its readout shows the author-disabled state.
3. **Given** a hidden loaded layer, **When** it is hidden and shown, **Then** it remains wanted and resident and becomes visible immediately when shown.
4. **Given** a source shared by a Manual or wanted Proximity layer of the active zone, **When** another layer referencing the same source leaves its proximity region, **Then** the shared source stays resident and protected until no wanted layer of the active zone requires it.
5. **Given** a zone with ready wanted layers and out-of-range Proximity layers, **When** aggregate environment status is reported, **Then** out-of-range Proximity layers do not make the zone report loading or unloaded; failures are reported only for layers that are currently wanted.
6. **Given** no player is bound in the active zone (whether editing or playing), **When** a Proximity layer exists, **Then** it is unwanted and stays unloaded; binding a player evaluates proximity normally, and switching between editing and playing never mutates the layer's streaming state.
7. **Given** an inactive zone containing Proximity layers, **When** another zone is active, **Then** those layers are not streamed or requested until their zone becomes active.

---

### User Story 4 - Keep streaming settings through authoring and reuse (Priority: P3)

A designer saves a scenario whose zone mixes Manual and Proximity layers, reopens it, captures and forks the scenario, restages the zone and undoes edits. Every streaming mode and its settings survive unchanged.

**Why this priority**: Streaming mode is authored state; losing it on save, fork or undo would break the authoring workflow and make proximity unreliable across sessions.

**Independent Test**: Create a zone with both modes and non-default proximity settings, save and reopen, capture/fork/restage, reset a layer to source, delete and undo the zone, and compare the streaming modes and settings.

**Acceptance Scenarios**:

1. **Given** a zone with mixed streaming modes and settings, **When** the project is saved and reopened, **Then** every layer's mode and carried settings match exactly.
2. **Given** a scenario containing mixed streaming modes, **When** it is forked or restaged into a zone, **Then** the resulting layers match the scenario's modes and settings exactly once.
3. **Given** a layer whose mode or proximity settings changed, **When** the change is undone or redone, **Then** the prior mode and settings return and the runtime loaded state follows them.
4. **Given** a layer of any streaming mode, **When** it is reset to source, **Then** its streaming mode and settings are preserved.
5. **Given** a zone containing Proximity layers is deleted and its deletion undone, **When** it returns, **Then** every layer returns with its mode and settings intact.
6. **Given** a source asset that cannot provide valid bounds, **When** a Proximity layer references it, **Then** the asset is reported invalid and the layer is reported failed when it is wanted, never silently treated as always loaded.

---

### Edge Cases

- The player enters a Proximity layer before its asynchronous load completes: no frame, zone transition, simulation, movement or cue waits for it and no placeholder collision is created; the layer appears when ready, with no duplicate or stale parts.
- A Proximity layer's load completes after the player has left its region: the layer stays unloaded and no late geometry appears.
- The player moves quickly, teleports, or switches zones: only the active zone's Proximity layers are evaluated; after the move, previously wanted layers leave and newly nearby layers begin loading normally.
- Several Proximity layers overlap or are near the player at once: all become wanted, and the existing active-set protection rule retains them together even if their total size exceeds the residency budget.
- An unloaded Proximity layer shares its source with a wanted layer of the active zone: the source remains protected; leaving proximity only stops that layer's own geometry and reference.
- Multiple Proximity layers reference the same source at different placements: each has its own world bounding box and runtime state, while the shared source is loaded once.
- An editable Proximity layer has individual parts moved outside its source bounds: the proximity region remains the source asset's bounds transformed by the layer placement; moved parts do not change it.
- An unloaded Proximity layer is hidden, shown, collision-enabled or collision-disabled: those settings are preserved and do not start a load by themselves.
- An asset has no geometry or no usable geometry bounds: it is an invalid source for Proximity and is reported as failed when wanted rather than producing an unbounded or always-loaded region.
- A Proximity layer's dwell and margins are edited while the player is near it: the next evaluation uses the new values with no duplicate layer or source request.
- Switching between editing and playing with a player bound: the layer's wanted/loaded state does not change; with no player bound, Proximity layers stay unloaded in both modes.
- Removing the last wanted layer leaves the zone usable with its standalone props, actors, waypoints, triggers, light and sky; aggregate status becomes Ready.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Each environment layer MUST carry exactly one authored streaming mode: Manual (carrying a loaded boolean) or Proximity (carrying proximity settings). The former standalone loaded setting MUST be removed; Proximity MUST NOT expose a separate loaded flag, and no legacy compatibility or migration is required.
- **FR-002**: A designer MUST be able to choose a layer's streaming mode from the layer details. Switching modes MUST be a single undoable and redoable step and MUST initialize the destination mode's carried settings to their authoritative defaults — Manual defaults loaded enabled, Proximity defaults its thresholds — rather than deriving them from runtime residency; a newly added layer MUST default to Manual with loaded enabled.
- **FR-003**: A Proximity layer's settings MUST include a load margin, an unload margin and a dwell time. They MUST be finite, non-negative, and the unload margin MUST be greater than or equal to the load margin; invalid edits MUST be refused without changing the layer or its history.
- **FR-004**: The runtime wanted state of a layer MUST be derived from its mode: Manual is wanted exactly when its loaded boolean is enabled; Proximity is wanted from the player-proximity decision. Deriving or changing runtime wanted state MUST NOT mutate authored settings, undo history or persisted project data.
- **FR-005**: Proximity MUST use a layer world-space AABB derived from the source asset's rendered geometry bounds — accounting for scene node transforms — transformed by the layer placement. This applies to Linked and Editable layers alike; moving editable parts MUST NOT alter the proximity region. The bounds MUST be available before the asset is loaded and MUST not require decoding geometry payloads, textures or rendering resources.
- **FR-006**: Source bounds MUST be finite, valid and conservative: they MUST cover all rendered geometry of the layer and MUST never exclude rendered geometry. If bounds are missing or invalid, the asset MUST be reported as invalid and a Proximity layer using it MUST be reported failed once it is wanted, never silently treated as always loaded.
- **FR-007**: Proximity MUST use the 3D Euclidean distance from the bound player actor's world position to the closest point on the layer's world AABB, with a player inside the AABB at distance zero. A layer becomes wanted when that distance is within the load margin, and remains wanted until the player is outside the unload margin for the full dwell time. The hysteresis and dwell MUST prevent repeated load/unload churn at a boundary.
- **FR-008**: Wanted layers MUST use the existing asynchronous loading, request, pin and reconcile lifecycle. Loading, unloading and proximity evaluation MUST NOT block the frame, zone transitions, simulation, movement or cues, and MUST NOT insert placeholder collision. Reaching a layer before it has loaded is an authoring failure, not a condition the engine gates or compensates for.
- **FR-009**: An unloaded Proximity layer MUST contribute no rendered geometry, viewport picking or selection, rendering/culling part statistics, or collision, as if absent from the scene, without being removed from the zone. Its authored parts, identity, order and settings MUST remain inspectable and preserved.
- **FR-010**: Unloading a Proximity layer MUST detach its geometry, picking, statistics and collision on the next frame and MUST only unpin its source for the existing budget-driven eviction; it MUST NOT eagerly release a source that fits within the residency budget. Re-entry while the source remains cached MUST restore the layer within the next rendered frame; after eviction it MUST load asynchronously and restore normally with no stale or duplicate geometry.
- **FR-011**: Manual layers MUST preserve the loaded/unloaded semantics of feature 117: a Manual-loaded layer remains wanted and protected while its zone is active, including the author-disabled readout for Manual unloaded, hidden layers staying loaded and collision-resident, and failed-source reporting only when loaded.
- **FR-012**: Shared-source safety MUST hold within the active zone: a source referenced by any wanted layer of the active zone MUST remain protected, and releasing one layer MUST NOT remove geometry, collision or residency from another wanted layer. Manual and Proximity layers in inactive zones MUST NOT request or protect their sources; those layers reconcile when their zone becomes active. When the total wanted set of the active zone exceeds the residency budget, all its wanted layers MUST remain protected under the existing active-set rule; only non-wanted sources become eligible for normal least-recently-used eviction. The engine MUST NOT cap, rank or reject wanted layers to enforce the budget; exceeding it through authored layer choices is an authoring responsibility.
- **FR-013**: Proximity MUST be evaluated for the active zone whenever a live player is bound, in editing and play alike; switching between editing and playing MUST NOT change any layer's runtime wanted state. When no live player is bound, Proximity layers of the active zone MUST be unwanted and unloaded. Inactive zones' layers of every mode MUST NOT be requested, streamed or protected until their zone becomes active.
- **FR-014**: The editor's per-layer readout MUST distinguish Manual disabled ("Unloaded (disabled)"), Proximity out-of-range ("Unloaded (proximity)" or equivalent distinct label), loading, resident, failed and incompatible states. Aggregate environment status MUST consider only currently wanted layers: out-of-range Proximity layers MUST NOT make a zone report loading or unloaded, and source failures MUST be reported only for layers that are currently wanted.
- **FR-015**: Streaming mode and its carried settings MUST be part of authored layer staging and MUST survive project save and reopen, scenario capture, forking, restaging, resetting to source, zone deletion/restoration, and undo/redo. Reapplying identical staging MUST leave no duplicate layers.
- **FR-016**: Operations over zones with mixed streaming modes MUST preserve the existing allocation-free steady state: evaluating proximity, reconciling modes and traversing unchanged layers MUST allocate no managed memory per frame while wanted membership is unchanged. Bounds metadata computation is a cold startup/scan operation and MUST not occur per frame.
- **FR-017**: Visibility and collision settings MUST remain independent of streaming mode. A hidden or collision-disabled Proximity layer MUST still stream if wanted, and toggling visibility or collision on an unloaded Proximity layer MUST NOT start a load by itself.
- **FR-018**: Standalone props, actors, waypoints, triggers, light, sky and non-layer runtime objects MUST retain their existing behaviour and MUST NOT be streamed by this feature.

### Key Entities

- **Streaming mode**: The authored residency intent of a layer — Manual (carries a loaded boolean) or Proximity (carries load margin, unload margin and dwell time).
- **Environment layer**: One placement of an environment asset in a zone, with identity, order, placement, visibility, collision, link, parts and one streaming mode.
- **Environment asset**: A reusable source of static geometry shared across layers and zones; exposes local-space geometry bounds for proximity streaming and shares residency through the existing cache.
- **Zone**: A playable location owning layers alongside standalone entities; only its active instance participates in proximity evaluation, using its bound player as the streaming anchor.
- **Staging / scenario**: The authored record of a zone's layers and settings, carried through save, capture, fork, restage and undo.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Switching any layer between Manual and Proximity updates its editor controls and carried settings immediately; invalid proximity values are refused in 100% of tested cases; undo and redo restore the prior mode and settings every time.
- **SC-002**: With several Proximity layers at different locations, moving the player through their regions produces the expected requests and residency changes with zero manual toggles and zero blocked frames or zone transitions.
- **SC-003**: Over 20 boundary crossings near a Proximity layer — staying between the load and unload margins — there are zero repeated load/unload cycles caused by boundary chatter; leaving beyond the unload margin unloads only after the dwell time expires.
- **SC-004**: An unloaded Proximity layer contributes zero rendered geometry, picking entries, part statistics and colliders; re-entering while its source is cached restores it within one rendered frame, and after eviction restores it asynchronously with zero duplicate or stale parts.
- **SC-005**: A Manual layer with loaded enabled remains resident across 20 player journeys across its active zone; a source shared by a wanted layer of the active zone remains protected through 20 proximity transitions with zero evictions, while sources referenced only by non-wanted layers or inactive zones become eligible for eviction under the existing budget.
- **SC-006**: Saving, reopening, capturing, forking, restaging, resetting and undoing a zone with 17 layers spanning both modes preserves every mode and setting exactly once, with zero legacy migration.
- **SC-007**: Metadata bounds match the rendered geometry's world union across translated, rotated, scaled and instanced scene nodes; a layer's world AABB matches its rendered geometry under non-identity placement; missing or invalid bounds are reported as source failures rather than always-loaded fallbacks.
- **SC-008**: With 17 layers of mixed modes, steady-state proximity evaluation and reconciliation allocate zero bytes per frame over 600 frames of camera motion while wanted membership is unchanged.
- **SC-009**: With no bound player, all Proximity layers are unloaded in both editing and playing; a bound player drives streaming identically in edit and play, switching between them changes nothing, and inactive zones produce zero Proximity requests.
- **SC-010**: The per-layer readout distinguishes Manual disabled, Proximity unloaded, loading, resident, failed and incompatible states in every tested combination; aggregate zone status excludes out-of-range Proximity layers from loading/unloaded reporting and reports failures only for wanted layers.

## Assumptions

- No legacy projects exist, so the old standalone loaded setting is removed rather than kept alongside the streaming modes.
- Proximity uses the source asset's world-space bounds transformed by the layer placement; individual edits to an editable layer's parts do not alter its proximity region in this feature.
- Gameplay is not gated on layer loading: entering a Proximity region while its source is still loading does not block movement or add waits. Reaching an unloaded layer is an authoring failure, not an engine concern; load margins, unloading margins and dwell time reduce pop-in, while movement gating, collision proxies and loading screens are out of scope.
- When the set of wanted layers exceeds the residency budget, all wanted layers stay protected under the existing active-set rule. Exceeding the budget through authored layer choices is an authoring responsibility; ranking, capping or refusing wanted layers by distance or priority is out of scope.
- The player anchor is the active zone's bound player actor's world position, and streaming evaluates around it in both editing and play; no bound player means Proximity layers stay unloaded. Multi-player, camera-driven streaming and editor-camera streaming are out of scope.
- Explicit trigger and cue operations for loading/unloading layers, neighbour prefetch graphs and transition waits are out of scope; only the authored streaming modes drive residency.
- Existing asynchronous loading, shared residency budget, least-recently-used eviction, hidden-layer semantics, collision independence and camera culling remain in effect. Residency protection is active-zone scoped: inactive zones reconnect through normal reconciliation when reactivated.
- Existing editor automation layer readouts reflect the streaming mode and its settings; no new editor automation mutation surface, cue operation or trigger behaviour is introduced.
- Bounds metadata is computed once during asset discovery as a cold operation; per-frame proximity checks must remain allocation-free.
