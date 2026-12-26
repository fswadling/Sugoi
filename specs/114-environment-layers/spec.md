# Feature Specification: Environment layers

**Feature Branch**: `main` (feature directory `114-environment-layers`)

**Created**: 2026-12-26

**Status**: Draft

**Input**: Compose a zone from independently placed environments. Reuse the school exterior across rooms, keep each environment's parts distinct from standalone props, and share loaded assets through the existing residency policy.

## Clarifications

### Session 2026-12-26

- Q: What happens if a saved editable part cannot be resolved against its source? → A: Mark only that layer incompatible, preserve its edits and offer an explicit reset to source. Asset change tracking is separate.
- Q: Should each zone have a fixed maximum number of environment layers? → A: No. Grow the collection dynamically, keep part capacity independent per layer and avoid allocations during steady-state traversal.
- Q: Which layers count toward readiness? → A: All layers, including decorative ones. Loading stays asynchronous and the editor stays responsive.
- Q: How should a failed layer be reported? → A: Identify the affected zone, layer, source and reason.
- Q: Should layer readiness or failure control zone transitions in feature 114? → A: No. Report aggregate status only. This supersedes the earlier gameplay waiting and failure halt decisions.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Place the school outside an existing classroom (Priority: P1)

A designer adds School Grounds to a furnished classroom in one action. They align the street with the windows, disable exterior collisions and keep editing desks and props inside.

**Why this priority** — This solves the immediate problem of combining hundreds of parts without rebuilding the room or consuming its prop allowance.

**Independent Test** — Start with Classroom, a placed book, an actor and a chosen sky. Add School Grounds, change its placement and remove it. Compare the interior and its contents before and after.

**Acceptance Scenarios**

1. **Given** all available prop positions are occupied, **When** the designer adds the grounds, **Then** the editor lists 349 classroom parts and 341 exterior parts under separate layers and retains every prop.
2. **Given** the exterior is visible, **When** the designer moves, rotates or uniformly scales it, **Then** the buildings move together and the desks, book, actor, lighting and sky stay in place.
3. **Given** exterior collision is disabled, **When** the player approaches exterior geometry, **Then** it remains visible and offers no obstruction while classroom walls still block movement.
4. **Given** two layers, **When** the designer removes either and undoes and redoes the removal, **Then** only that layer and its own parts leave or return with their correct settings.
5. **Given** a locked exterior, **When** a designer tries to move or remove it, **Then** the editor blocks the edit until unlocked. Hiding it after unlocking removes its parts from the visible count and viewport selection while preserving its collision setting.

### User Story 2 - Reuse scenery across rooms (Priority: P1)

A designer places the same grounds outside two rooms with different offsets. Players see the same town from different viewpoints without reloading the shared exterior on every room change.

**Why this priority** — Reuse must preserve both spatial continuity and the benefit of loading a large asset once.

**Independent Test** — Give two otherwise empty zones a shared exterior. Offset one placement by eight metres. Alternate between the zones, then leave both and return after forcing the exterior out of the cache.

**Acceptance Scenarios**

1. **Given** matching room cameras and orientations, **When** one exterior placement shifts eight metres, **Then** the same landmark shifts by eight metres along that axis in that room alone.
2. **Given** the grounds have loaded, **When** the player switches directly between these rooms or the designer deletes the inactive room, **Then** the grounds remain resident without a second load.
3. **Given** the grounds were evicted while away, **When** the player returns, **Then** the correct placement and collision settings return after loading, with no stale scenery from the previous room.
4. **Given** a working classroom and an unreadable exterior, **When** the zone opens, **Then** the classroom remains usable in the editor, the failed layer is identified and its placement survives a save.

### User Story 3 - Preserve local edits and shared updates (Priority: P2)

A designer keeps the exterior linked to its source while customising a classroom's desk arrangement. They save the scenario and reuse it without losing those choices.

**Why this priority** — Designers can update the whole town once and retain individual room layouts across sessions.

**Independent Test** — Place two copies of one environment. Make one editable, move a part and delete another. Register the scenario, save, reopen and fork it. Compare both placements.

**Acceptance Scenarios**

1. **Given** two layers with identically named parts, **When** the designer edits a part in one editable layer, **Then** the other instance is unchanged and undo restores the intended part.
2. **Given** linked grounds in two rooms, **When** a building is added to the source and the project is reopened with the revised asset, **Then** both rooms show it at their own offsets without reauthoring either room.
3. **Given** a saved arrangement, **When** a scenario is forked into a new or existing zone, **Then** the resulting layers match the saved arrangement exactly once, including local deletions, duplicates and layer settings.
4. **Given** an existing project with empty and single-environment zones, **When** reopened and saved again, **Then** empty zones remain empty and each existing environment retains its authored parts, appearance and interactions.
5. **Given** an editable layer with an unresolved part, **When** the designer saves and reopens the project, **Then** the saved edits remain available and other layers work. Reset restores the source layout at the same placement. Undo restores the incompatible arrangement.

### Edge Cases

- Removing the last layer leaves a usable zone with its own props, actors, waypoints, triggers, lighting and sky.
- Removing a loading layer and adding another with the same name must never let a late load or an old selection target the replacement.
- A layer with all its editable parts deleted stays empty on reload. A linked layer awaiting its first load still retains its source.
- Invalid scales or per-layer part capacity overruns must be reported before applying a partial change. Existing selections and unrelated edits survive refusal.
- If the active scenery exceeds the residency budget, retain the active set under the existing protection rule. When protection ends, eligible assets return to normal eviction.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: A zone MUST support zero, one or multiple named environment layers, including repeated placements of the same asset. Each layer owns its parts independently. Standalone props remain a separate zone-owned category with their existing capacity, placement, editing and loading behaviour.
- **FR-002**: Designers MUST be able to add an entire environment from the asset browser, inspect layers and their parts in the outliner, rename a layer and remove it independently. The supplied Classroom and School Grounds MUST fit together with all parts intact.
- **FR-003**: Each layer MUST support translation, rotation and positive uniform scale around its asset origin. Rendering, visibility checks, picking and enabled collisions MUST agree on transformed placement, including after undo.
- **FR-004**: Visibility, collision and editing lock MUST be independent layer settings. Hidden geometry is absent from rendering and viewport selection. Disabled collision creates no physical obstruction. A locked layer blocks edits and removal until unlocked through the inspector.
- **FR-005**: Linked layers MUST obtain their parts from the referenced asset on load and preserve only the link and placement settings in the scenario. Designers MUST be able to make a loaded layer editable, retaining its current arrangement. Editing individual parts requires an editable layer.
- **FR-006**: Editable layers MUST retain existing part selection, rename, transform, duplication and deletion operations. Each operation MUST resolve to one owning layer even with duplicate names or repeated assets. Removed parts and layers MUST leave no actionable stale selections.
- **FR-007**: Layer and part edits MUST participate in zone-aware undo and redo. Undoing a conversion MUST restore linkage. A failed edit MUST leave the prior arrangement intact.
- **FR-008**: Scenario capture, fork, restaging, zone deletion and restoration, project save and reopen MUST preserve layer order, identity within the zone, source, settings and editable part arrangements. Reapplying identical staging MUST leave no duplicate layers. Existing projects MUST open with zero layers or one editable layer preserving previous behaviour.
- **FR-009**: In editor and play, each visible layer MUST participate in existing per-part camera culling and part statistics. Moving or hiding a layer MUST update the next rendered frame. Off-camera parts retain their enabled collisions. Only the active zone participates in play physics.
- **FR-010**: All layers in the active zone MUST have their source assets requested asynchronously and protected from cancellation and eviction, including while loading. Repeated references MUST share one resident asset. A direct room switch MUST maintain continuous protection for shared sources.
- **FR-011**: On removal, replacement, zone switch or clear, Sugoi MUST reassess all source references. Releasing one owner MUST preserve other active uses. Inactive sources are eligible for existing least-recently-used eviction. A return after eviction MUST restore the correct parts and interactions without stale or duplicate geometry.
- **FR-012**: The editor MUST show each layer's source and loading, resident, unloaded or failed state. A failed load MUST identify the layer and source, preserve authored settings and leave other layers usable. A late completion MUST affect only current references.
- **FR-013**: If an existing part lookup fails for an editable layer in an otherwise loaded asset, Sugoi MUST report that layer as incompatible, leave it out of rendering and collision, and preserve its saved edits. Only an explicit reset to source may replace that arrangement with the current source layout. Reset MUST retain the layer’s placement and settings and support undo.
- **FR-014**: A zone MUST support a dynamically sized collection of layers with no predefined layer count limit. Each layer MUST retain its own part capacity. Adding or removing layers MUST preserve surviving layer and part identities. Traversing layers after loading and initial sizing MUST allocate no memory per frame while membership is unchanged.
- **FR-015**: The editor MUST report aggregate environment status for each zone. Report Failed if any layer failed or is incompatible, identifying each affected zone, layer, source and reason. Otherwise report Ready if every layer is usable, including hidden and collision-disabled layers, or if the zone has no layers. For remaining zones report Loading if any layer is loading and Unloaded otherwise. Status MUST update as layers change. Loading stays asynchronous and the editor stays responsive. Reporting MUST preserve current zone switching, simulation and cue behaviour.

### Key Entities

- **Zone** — A playable location owning its layers, standalone props, actors, waypoints, triggers, light and sky.
- **Environment asset** — A reusable source of static scenery shared across placements and rooms.
- **Environment layer** — One placement of an asset in one zone, with a name, transform, settings and linked or editable parts.
- **Environment part** — One piece of scenery belonging to exactly one layer. Its local placement follows that layer.
- **Standalone prop** — An independently placed object that remains in the zone when any layer is removed.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A designer adds the complete exterior in one asset placement. All 690 source parts are accounted for across the two layers, with zero displaced props or changed interior placements.
- **SC-002**: Across 20 direct switches between two rooms with a loaded shared exterior, the shared exterior has zero evictions and zero repeat loads. Both rooms retain their distinct landmark offsets.
- **SC-003**: After a save, reopen and scenario fork, every layer setting and all local part edits match the original arrangement. Both linked rooms reflect a newly added source building on the next load.
- **SC-004**: In the removal, failed-load and eviction tests, zero unrelated objects change and no removed layer reappears unexpectedly. A return after eviction restores the same visible and collidable placements.
- **SC-005**: An existing empty zone and an existing furnished single-environment zone both round-trip without manual conversion, missing parts or changes to prop count.
- **SC-006**: Open a zone with 17 small layers from distinct valid sources within the residency budget. All 17 finish loading without manual retries. Remove the middle layer and add another. All 16 surviving placements retain their edits and selections. After warm-up, measure zero allocations from layer traversal over 600 frames of camera motion.
- **SC-007**: With one layer ready and the other loading, verify Loading in either completion order, then Ready after both finish. With one failed and one loading, verify Failed and the diagnostic. Remove the failed layer and verify Loading. Remove the final layer and verify Ready. Confirm that none of these states introduces a wait or halt in zone switching, simulation or cue execution.

## Assumptions

- Zone transition policy is deferred to a separate feature. Gameplay waiting, failure halts, new preload cues and transition effects are outside scope.

- New additional layers default to linked, visible, unlocked, collision-enabled and placed at the origin with identity rotation and unit scale. Designers can disable collision for distant scenery.
- Editable arrangements depend on compatible source geometry. Feature 114 uses existing part lookup checks. Manifest versioning, detection of reordered geometry that still passes those checks, automatic remapping and file monitoring are outside scope.
- The existing scenario-owned zones, shared residency budget, asynchronous loading and camera culling remain in effect. Hidden layers in the active zone stay protected so visibility changes are immediate once loaded.
- Reuse comes from referencing the same environment asset. Cross-zone inheritance, importing entire zones, nested layers, generic prefabs, permanent residency reservations and changes to prop streaming are excluded.
