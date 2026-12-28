# Feature Specification: Environment layer unloading

**Feature Branch**: `117-layer-unloading`

**Created**: 2026-12-27

**Status**: Draft

**Input**: User description: "Add an authored Loaded toggle to environment layers so a layer can be intentionally unloaded without being hidden or removed"

## Clarifications

### Session 2026-12-27

- Q: When a layer is marked unloaded, should its source asset stay cached until normal memory pressure evicts it, or be freed immediately? → A: Stay cached until existing budget-based eviction reclaims it (lazy). Setting Loaded again must restore the layer snappily from cache; unloading must not eagerly release sources that fit the budget.
- Q: When a layer is intentionally unloaded and its source asset is missing or invalid, should the editor report the problem before the layer is loaded, or wait until it is loaded? → A: Wait until loaded; an intentionally unloaded layer reports no source problem until it is set to loaded.
- Q: Should a designer be able to change a layer's Loaded setting while the layer is locked, or must the layer be unlocked first like its other settings? → A: Locked blocks the Loaded change until unlocked, consistently with visibility, collision and placement.
- Q: When a zone has intentionally unloaded layers alongside its loaded ones, how should the editor's zone-level environment readout present that? → A: Report the loaded layers' status as today and add the count of intentionally unloaded layers (e.g. "Ready (2 unloaded)").
- Q: What should an intentionally unloaded layer's per-layer state readout be called, so it is distinguishable from a layer that is simply waiting to load? → A: "Unloaded (disabled)" for intentional unloading; plain "Unloaded" remains the transient state.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Park a layer as unloaded (Priority: P1)

A designer has a town zone with a macro town layer and a building-interior layer. They mark the interior layer as unloaded so it neither loads nor holds resources until needed, while it stays in the zone's layer list with its placement, settings and parts intact. Later they switch it back to loaded and the interior returns unchanged.

**Why this priority**: This is the core capability — a deliberate "not loaded" resting state for a layer, which later features (triggers, cues, proximity) can drive. Without it there is no way to keep a layer in a zone without loading it.

**Independent Test**: On a zone with two loaded, resident layers, switch one to unloaded and observe its geometry, collision and picking disappear while the other layer and all other entities are unchanged; switch it back and observe it restored with placement, settings and parts intact (loading asynchronously if needed).

**Acceptance Scenarios**:

1. **Given** a zone with a loaded, resident layer, **When** the designer marks the layer unloaded, **Then** the layer's geometry, collision and viewport picking disappear on the next frame, and no other entity moves, appears, disappears or changes.
2. **Given** a layer is marked unloaded, **When** the zone is active, **Then** the layer is not requested from storage, is not held as a required resident source, contributes no rendering or culling part counts (its authored part list remains inspectable as layer metadata) and creates no obstruction.
3. **Given** an editable layer with local part edits, **When** it is unloaded and later loaded again, **Then** its placement, visibility, collision, lock, link and part arrangement (edits, deletions, duplicates) are exactly as left, and its geometry appears exactly once with no stale parts.
4. **Given** an unload or load change on a layer, **When** the designer undoes or redoes it, **Then** the layer's loaded state and everything it affects return to the prior state.
5. **Given** a locked layer, **When** the designer tries to change its loaded state, **Then** the change is refused until the layer is unlocked.
6. **Given** two layers that share one source asset, **When** the designer unloads one of them, **Then** the other loaded layer keeps its geometry and collision in the same or another zone.

---

### User Story 2 - Separate "unloaded" from "hidden" (Priority: P2)

A designer wants to tell a hidden layer (kept loaded for instant reveal, still colliding) apart from an unloaded layer (not loaded at all). They hide a loaded layer and it stays resident; they mark a layer unloaded and it stops loading and rendering regardless of its visible setting. The editor clearly shows which state each layer is in.

**Why this priority**: Hide/show is the existing presentation control and must keep its instant behaviour; unloading is a residency control. Confusing the two would either break instant hide/show or hide the new capability. Distinct readout and state make the feature understandable and safe.

**Independent Test**: On a zone with hidden and unloaded layers, check that hiding a loaded layer leaves it resident and instantly showable, that an unloaded layer is absent from render, picking and collision regardless of its visible checkbox, and that the layer readout names intentional unloading distinctly from loading, resident, failed, incompatible and unexpected unloaded states.

**Acceptance Scenarios**:

1. **Given** a loaded layer, **When** the designer hides it, **Then** it remains loaded and resident and becomes visible immediately when shown again.
2. **Given** an unloaded layer, **When** its visible setting is toggled, **Then** the layer neither renders nor loads, and the visible setting is preserved for when it is loaded again.
3. **Given** a layer marked unloaded, **When** the designer reads its state, **Then** it shows the distinct intentional status "Unloaded (disabled)", different from loading, resident, transient or unexpected "Unloaded", failed and incompatible.
4. **Given** a layer is unloaded while its source was loading, **When** the load completes, **Then** the layer remains unloaded and no late geometry appears until the designer loads it.
5. **Given** a part in an editable layer is selected, **When** the layer is marked unloaded, **Then** that part selection is dropped; the layer itself remains selectable and its layer-level details remain editable (subject to lock).
6. **Given** a played zone with unloaded layers, **When** the zone is entered, **Then** unloaded layers stay unloaded and loaded layers load as before with no added wait that blocks play.

---

### User Story 3 - Keep the choice through authoring and reuse (Priority: P3)

A designer saves a scenario whose town zone has a loaded macro layer and unloaded interior layers. Reopening the project, capturing and forking the scenario, or restaging the zone preserves which layers are loaded. Existing projects without this choice open with every layer loaded.

**Why this priority**: An authored setting is only useful if it survives the authoring pipeline: save and reopen, scenario capture, fork, restage and undo. The default must preserve all existing content.

**Independent Test**: Create a zone with a mix of loaded and unloaded layers, save and reopen, fork into another zone, restage, and delete and undo the zone; compare loaded states and layer settings. Open a pre-existing project and confirm every layer is loaded and unchanged.

**Acceptance Scenarios**:

1. **Given** a zone with loaded and unloaded layers, **When** the project is saved and reopened, **Then** each layer's loaded state and other settings match exactly.
2. **Given** a scenario with loaded and unloaded layers, **When** it is forked or restaged into a zone, **Then** the resulting layers match the scenario's loaded states exactly once.
3. **Given** an existing project created before this feature, **When** it is opened, **Then** every layer is loaded as before and no layer is unloaded unexpectedly.
4. **Given** a layer marked unloaded, **When** the layer is reset to source, **Then** its loaded state and other settings are preserved.
5. **Given** a zone with unloaded layers is deleted, **When** its delete is undone, **Then** the layers come back with their loaded states intact.
6. **Given** a zone with one loaded layer ready and other layers unloaded, **When** the editor reports the zone's environment status, **Then** it reports Ready for the loaded layers and shows how many layers are intentionally unloaded, and loading, unloaded or failed status reflects only loaded layers.

---

### Edge Cases

- Unloading the last layer in a zone leaves the zone usable with its own props, actors, waypoints, triggers, light and sky; aggregate status becomes Ready.
- Unloading a layer whose source is shared with a loaded layer in the same or another zone leaves the shared source protected.
- Unloading a layer while its source is queued or loading suppresses any late appearance; loading it later starts a normal asynchronous load.
- Loading a layer whose source is still resident makes it usable promptly without re-reading storage; if the source was evicted, it loads asynchronously and becomes usable when ready with no stale geometry.
- Marking a failed or incompatible layer unloaded stops presenting it and its source is not requested; marking it loaded again re-evaluates it.
- An intentionally unloaded layer with an unknown, missing or invalid source reports no problem while unloaded; setting it to loaded surfaces the failure (unknown asset, decode failure or incompatible parts).
- Unloading a hidden or collision-disabled layer preserves those settings; showing it or enabling collision while unloaded does not load it.
- A layer's rendering/culling part counts and viewport selection exclude an unloaded layer (its authored part list remains inspectable as layer metadata); its layer row and layer-level settings remain selectable.
- Unloading a loading layer and loading it again before completion does not create duplicate geometry or leave the layer stuck loading.
- Toggling loaded on a non-active zone, or preparing a zone with unloaded layers, does not request those sources; switching to the zone does not load them until marked loaded.
- A source referenced only by unloaded layers is not held as required and is reclaimed under the existing memory policy; it is not evicted while any loaded layer requires it.
- Repeated staging with identical layers and loaded states does not duplicate layers or change loaded state.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Every environment layer MUST carry an authored loaded setting, independent of its visibility, collision and lock settings. New layers and existing projects without this setting MUST default to loaded.
- **FR-002**: A designer MUST be able to switch a layer between loaded and unloaded from the editor's layer details. The change MUST be a single undoable and redoable step and MUST be refused while the layer is locked.
- **FR-003**: While a layer is unloaded it MUST contribute no rendered geometry, no viewport picking or selection, no rendering or culling part statistics (its authored part list remains inspectable as layer metadata) and no collision or physical obstruction, as if absent from the scene, without being removed from the zone.
- **FR-004**: An unloaded layer MUST NOT be requested from storage or held as a required resident source. Unloading MUST NOT eagerly release a source that fits the existing residency budget: a source used only by unloaded layers MUST simply become eligible for the existing budget-based eviction policy, so a layer re-loaded while its source remains cached restores from cache without re-reading storage. A source also used by any loaded layer (in the same or another zone, or required by the active zone) MUST remain protected and become eligible only when nothing loaded requires it.
- **FR-005**: Loading a layer again MUST be asynchronous and MUST preserve its identity, order, name, placement, visibility, collision, lock, link and part arrangement (including local edits, deletions and duplicates). When its source remains cached, re-loading MUST restore the layer's geometry and collision within the next rendered frame. Its geometry MUST reappear exactly once, with no stale parts, and the frame MUST NOT block waiting for it.
- **FR-006**: Unloading a layer while its source is queued or loading MUST leave the layer unloaded when that work completes; no late geometry or presence may appear until it is loaded again. Loading it again before completion MUST NOT duplicate geometry or leave the layer stuck loading.
- **FR-007**: An unloaded layer MUST remain in the zone's layer collection and outliner with its identity, order, placement and settings. It MUST remain selectable as a layer and its layer-level name, placement and settings MUST remain editable under existing lock rules. Part-level viewport selection and editing MUST require the layer to be loaded; a part selection belonging to a layer that becomes unloaded MUST be cleared.
- **FR-008**: The zone's aggregate environment status MUST consider only loaded layers: a zone whose loaded layers are ready reports Ready even when other layers are intentionally unloaded; intentionally unloaded layers MUST NOT make the zone report loading or unloaded. Failures MUST be reported only for layers currently loaded, including unknown or invalid sources; an intentionally unloaded layer reports no source problem until it is loaded. This amends the aggregate readiness rule of feature 114.
- **FR-009**: The editor's per-layer readout MUST identify intentional unloading distinctly from loading, resident, transient or unexpected unloaded, failed and incompatible states: an intentionally unloaded layer MUST read "Unloaded (disabled)" while a plain "Unloaded" remains the transient or unexpected state. The editor's zone-level environment readout MUST report the loaded layers' status as today and additionally show how many layers are intentionally unloaded (for example, a Ready status with an unloaded-layer count).
- **FR-010**: The loaded setting MUST be part of authored zone staging and MUST survive saving and reopening a project, scenario capture, forking, restaging, resetting a layer to source, and undoing or redoing layer and zone operations. Forking or restaging MUST install unloaded layers unloaded, and re-applying identical staging MUST leave no duplicates.
- **FR-011**: Activating or switching to a zone, and preparing or staging a non-active zone, MUST NOT request unloaded layers; loaded layers continue to load as before. No new wait or halt in zone switching, simulation or cue execution may be introduced.
- **FR-012**: Visibility and unloading MUST remain independent. A hidden loaded layer MUST remain loaded and resident and MUST become visible immediately when shown. An unloaded layer MUST NOT render regardless of its visibility setting, and changing visibility or collision on an unloaded layer MUST NOT load it; the authored visibility and collision settings MUST be preserved and take effect when the layer is loaded again.
- **FR-013**: Shared-source safety: toggling one layer's loaded state MUST NOT remove geometry, collision or residency from any loaded layer in the same or another zone.
- **FR-014**: Operations over zones containing unloaded layers MUST preserve the existing allocation-free steady state: traversing layers and reconciling unchanged loaded states over consecutive frames MUST allocate no memory per frame while membership and load states are unchanged.

### Key Entities

- **Environment layer**: One placement of an environment asset in a zone, with a name, placement, visibility, collision, lock, link, parts and a loaded/unloaded setting.
- **Environment asset**: A reusable source of static scenery shared across layers and zones; its residency is shared and governed by the existing cache.
- **Zone**: A playable location owning layers alongside its standalone props, actors, waypoints, triggers, light and sky; aggregate environment status is reported for its layers.
- **Staging / scenario**: The authored record of a zone's layers and settings, carried through save, capture, fork and restage.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Marking a resident layer unloaded removes its rendered geometry and colliders by the next frame, with zero changes to any other entity's placement, visibility or collision.
- **SC-002**: With a zone containing ready loaded layers and any number of unloaded layers, the editor reports Ready; over 600 frames and 20 zone switches, unloaded layers produce zero load requests.
- **SC-003**: After unloading and loading again an editable layer — including after its source has been evicted — the layer has exactly the same part count, arrangement, edits, deletions and placement as before, with zero duplicate or stale parts and no blocker to the frame.
- **SC-004**: Saving, reopening, capturing, forking and restaging a zone with a mix of 17 loaded and unloaded layers preserves every layer's loaded state and other settings exactly once; an existing project opens with every layer loaded and unchanged.
- **SC-005**: Undo and redo of a loaded-state change restores the prior state and its visible effects in every case tested; attempts to change a locked layer's loaded state are refused.
- **SC-006**: With 17 layers (some loaded, some unloaded), steady-state traversal and reconciliation allocate zero bytes per frame over 600 frames of camera motion, and no load is requested for unloaded layers.
- **SC-007**: A source shared by a loaded layer and an unloaded layer remains resident and protected through 20 zone switches (zero evictions of the in-use source), while a source used only by unloaded layers becomes eligible for eviction under the existing budget.
- **SC-008**: Unloading a layer while its source is loading leaves it unloaded after completion in 10 out of 10 trials, with zero late appearances; loading it again then restores it normally.
- **SC-009**: Hiding a loaded layer leaves it resident and instantly re-showable; an unloaded layer never renders even when marked visible; changes to visibility or collision on an unloaded layer never start a load.
- **SC-010**: Marking a layer unloaded while its source fits within the residency budget frees zero cached sources eagerly; setting it loaded again restores its rendered geometry and collision within one rendered frame, without re-reading storage.
- **SC-011**: For a zone mixing loaded and intentionally unloaded layers, the editor's zone-level readout shows the loaded layers' status and the exact count of intentionally unloaded layers in every tested combination (ready, loading, failed, and all layers unloaded).
- **SC-012**: The per-layer readout shows "Unloaded (disabled)" for an intentionally unloaded layer and plain "Unloaded" for a transient or unexpected one across the tested states.

## Assumptions

- This feature provides the authored/manual loaded control only. Automatic activation — by triggers, cues, proximity streaming, prefetch or transition waits — is deferred to later features; no new trigger or cue behaviour is introduced here.
- The loaded setting is per layer, not per asset or per zone; sources remain shared through the existing residency cache.
- The existing lock rule applies: a locked layer blocks all settings edits, including the loaded setting, until unlocked.
- An intentionally unloaded layer's source is not resolved or validated until it is loaded, so source failures are reported only when the layer is loaded.
- A part selection belonging to a layer that becomes unloaded is cleared; the layer-level selection is preserved.
- Existing projects and layers default to loaded, so current behaviour is unchanged unless a designer opts a layer out.
- Existing visibility and collision controls and their existing semantics (including hidden layers staying loaded and collidable) remain unchanged.
- Existing asynchronous loading, shared residency budget, eviction and camera culling policies remain in effect; no blocking load waits are added. Unloading makes a source eligible for existing eviction rather than freeing it eagerly, so a re-load within budget restores from cache.
- Undo integration uses the existing undo history; no separate history is introduced.
- The existing MCP editor server mirrors editor parity for layers: layer readouts expose the loaded setting and part edits follow the loaded-layer gate; no new MCP tool, cue op or trigger behaviour is added.
