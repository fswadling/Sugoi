# Feature Specification: Paint surface layers with splat maps

**Feature Branch**: `127-paint-surface-layers`

**Created**: 2026-12-31

**Status**: Draft

**Input**: Paint grass and other project textures onto imported glTF materials or project textures using a resizable viewport brush. Give each painted surface its own splat map with four fixed, independently usable channels. Keep coverage available for future grass placement.

## Clarifications

### Session 2026-12-31

- Q: What happens when grass is painted over gravel? → A: Replace existing coverage proportionally. Full-strength grass completely replaces gravel regardless of channel order.
- Q: How does brush strength accumulate when painting the same area? → A: Accumulate once per stroke. Separate 50% strokes on bare ground produce 50%, 75% and 87.5% coverage.
- Q: Should one brush stroke cross environment parts? → A: No. Limit each stroke to the selected environment part or standalone prop, even when neighbours share its shader and layer.
- Q: Should material slots within a single part or prop share a splat map? → A: Yes. All layered slots use one map per part or prop, even with different shader definitions. Unlayered slots remain unaffected.
- Q: What happens when a shared shader’s channel texture is replaced or removed? → A: The replacement inherits the channel’s paint. Removing the texture keeps that coverage dormant for reuse.
- Q: Does an imported base have a repeat size in metres, or does repeat size apply only to project textures? → A: Repeat size applies only to project textures, including a project-texture base. An imported base keeps the model’s original texture coordinates, factors and maps, with no repeat setting or control.
- Q: When the author undoes the first stroke that created a target's splat map, should the map and its extent be removed, or kept as an all-zero map? → A: Undo removes the map entirely, returning the target to the unpainted no-map state. Redo recreates the same map with the same origin, extent, resolution and coverage.
- Q: For a target whose layered material slots enable different channels, which channels should be selectable in paint mode: any channel enabled in at least one layered slot, or only channels enabled in every layered slot? → A: Any channel enabled in at least one layered slot of the target. The editor lists the channel and, per layered slot, its texture or that the slot does not use that channel; proportional replacement can still reduce that slot's other enabled channels.
- Q: If the author changes brush settings (radius, strength, hardness, or the paint/erase channel) while a drag is in progress, should the in-progress stroke keep the settings it started with, apply the changes live, or cancel? → A: The stroke keeps the settings captured at its start; mid-stroke changes update the preview and apply from the next stroke.
- Q: Where should the paint density setting live: as a per-target value chosen before that target's map is created, as one project-wide default for all newly created maps, or both? → A: A per-target setting for the selected target before its map is created, defaulting to 32 samples per metre; once created it is fixed and shown read-only.
- Q: What happens when the author erases every painted pixel? → A: The map keeps its origin, extent and resolution for later strokes. Erasing does not remove the map; explicit Reset Paint returns the target to the unpainted no-map state and allows a new density.
- Q: How can an author recover from damaged saved paint? → A: Restore the missing paint data, or use Reset Paint to discard the damaged reference and start again; registration unblocks once no unresolved paint remains.
- Q: When a registration is undone or redone, should the live scene's paint change too? → A: No. Registration undo and redo change only the scenario's registered paint; paint-stroke undo and redo change only the live scene and leave registered paint intact.
- Q: Where is Reset Paint available when a target still has stored paint but its shader is no longer layered? → A: From the target's Inspector whenever stored paint exists, regardless of the current shader or paint eligibility.
- Q: Which axes determine a target's initial resolution when it is rotated or scaled? → A: Its local XZ extents with physical scale applied, independently of world rotation and translation.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Paint grass over imported paving (Priority: P1)

An author wants grass along the edge of a courtyard. They choose a shared layered shader with an imported base, assign a grass texture to Red, select the courtyard part and paint in the viewport. They use a wide brush for the lawn and a narrow, soft brush near the path. The original stones remain visible in the gaps.

**Why this priority**: This delivers a usable painting workflow on existing models without requiring the author to recreate their materials or prepare a paint image.

**Independent Test**: Use two instances of the same opaque courtyard with distinct stone and brick material slots. Paint only the first, resize the brush, erase a patch, cancel a stroke and undo the last completed stroke.

**Acceptance Scenarios**

1. **Given** an unpainted imported base, **when** the author assigns the layered shader, **then** both slots retain their original appearance under the chosen lighting.
2. **Given** Grass on Red, **when** the author drags across the paving, **then** grass appears continuously under the brush, blending at soft edges. Unpainted areas and the other courtyard remain unchanged.
3. **Given** a one-metre radius, **when** the author halves it, **then** the visible footprint and the next stroke both halve in diameter, with earlier marks unchanged.
4. **Given** a painted area, **when** the author fully erases Red, **then** the original material reappears. Undo restores the grass and redo removes it again.
5. **Given** a stroke in progress, **when** the author cancels, **then** the exact pre-stroke appearance returns and history is unchanged.
6. **Given** adjoining field parts with the same layered shader in one environment layer, **when** the brush straddles their seam or moves onto the neighbouring part, **then** only the selected part receives paint.
7. **Given** a painted target, **when** the author erases all coverage and then paints again, **then** the map keeps its existing extent and resolution. Reset Paint returns the target to unpainted in one undo and lets the next stroke choose a new density.

---

### User Story 2 - Compose and reuse four paint layers (Priority: P2)

An author combines soil, grass, gravel, mud and leaves. They reuse the definition on several pieces of ground, change the grass repeat size and switch lighting without repainting.

**Why this priority**: Stable channel identities allow reusable material choices and independent local detail.

**Independent Test**: Start with a project texture base and four distinct textures. Paint each separately and overlap them. Clear and restore a channel, then change lighting and inspect a second placement.

**Acceptance Scenarios**

1. **Given** a soil base, **when** the author configures Red, Green, Blue and Alpha, **then** all four are independently paintable and the unpainted soil remains visible. Alpha controls the fourth layer's coverage while the surface stays opaque.
2. **Given** full grass on Red, **when** the author paints gravel on Green at half coverage, **then** the overlap mixes gravel and grass equally. Fully erasing Green leaves half grass and half base. Undoing both strokes restores full grass.
3. **Given** two placements using the same definition, **when** the author changes a layer texture or tile size, **then** both update in their existing painted regions. Changing lighting preserves the same coverage and map choices.
4. **Given** Blue painted with mud on two fields, **when** the author replaces mud with gravel, **then** gravel follows each field’s existing Blue marks. Removing Blue reveals the base in its share. Restoring Blue after registration and reopening brings back the same pattern if no intervening strokes touched it.
5. **Given** one part with Grass on Red in one slot, Gravel on Red in another and an unlayered third slot, **when** a full-strength Red stroke spans all three, **then** the first shows grass, the second gravel and the third its original material. One undo restores the entire part.
6. **Given** one part whose two layered slots share a map, one enabling Red and Green and the other enabling only Green, **when** Green has full coverage and the author paints Red at full strength, **then** the first slot shows grass and the Green-only slot shows its base, with the editor having indicated before painting that the Green-only slot's enabled coverage is reduced by proportional replacement.

---

### User Story 3 - Keep paint attached and save it safely (Priority: P3)

An author paints one field, registers a scenario, duplicates the field and changes the copy. They can revisit the original scenario without finding later strokes baked into it.

**Why this priority**: Local painting must survive normal scene editing and registration without damaging shared assets.

**Independent Test**: Register a painted prop and an environment part. Transform and duplicate the prop, repaint the copy, switch zones and save a second scenario. Reopen both scenarios and compare the paint.

**Acceptance Scenarios**

1. **Given** a painted placement, **when** it moves, rotates or scales, **then** paint follows the same local features while project textures retain their repeat sizes in metres.
2. **Given** a duplicate, **when** the author changes its paint, **then** only the copy changes from their initially identical patterns.
3. **Given** registered paint, **when** the author makes further local strokes and reopens the registered scenario without registering again, **then** the earlier paint returns. Registering a second scenario preserves each version independently.
4. **Given** a painted part, **when** the author hides and shows it, reloads its layer or returns to its zone, **then** the current paint remains aligned.
5. **Given** a target whose saved paint is damaged or missing, **when** the author restores the missing paint data, **then** the diagnostic clears and accepted work is unchanged.
6. **Given** a target whose saved paint is damaged or missing, **when** the author uses Reset Paint from the Inspector, **then** the damaged reference is discarded, the target returns to unpainted and registration is unblocked once no unresolved paint remains, even if the target's current shader is unlayered.
7. **Given** a field registered with grass, **when** the author paints gravel, registers again and undoes the registration, **then** the registered scenario shows grass while the live scene keeps gravel; redo restores the registered gravel.

### Edge Cases

- Clip the footprint to the selected part or prop. Losing the hit must not draw a line across empty space when painting resumes. Releasing the mouse outside the target commits any effective stroke already accumulated; a miss only clears the interpolation anchor. Occlusion is tested at the brush centre only at sampled cursor positions (per displayed frame/input sample), not at interpolated brush centres: a hidden target or an occluding part or prop at the cursor interrupts the stroke like a miss and must not be painted through, while a fast stroke jumping across a thin occluder between two valid sampled hits may paint beneath it (accepted for this version). The brush footprint may extend beneath neighbouring geometry on the selected target; full footprint visibility is not required.
- A zero-width or zero-depth footprint cannot be painted. Explain why and leave the scene unchanged. A horizontal plane with zero height is valid.
- Where two points on one target share local X and Z, they share coverage. Separate parts at the same coordinates remain independent.
- An environment part whose name and submesh range collide with another live part in its layer is an ambiguous target: refuse painting with an actionable diagnostic instead of sharing one map across the twins.
- When editing the definition, a renamed texture must update every layer reference. Deleting a referenced texture, assigning a layered shader to a blended slot or entering a fifth channel must fail without changing accepted work.
- A previously painted model re-exported with different bounds retains its original paint extent. Newly exposed areas outside it show the base without edge smearing or repetition.
- Missing or damaged saved paint must be distinguishable from an intentionally unpainted surface. The author can restore the missing paint data or explicitly discard the damaged reference with Reset Paint and start again. Retry Load is offered only for damaged references; healthy stored paint offers Reset Paint only and unpainted targets offer neither. A failed save must leave the last successful registration recoverable. A failed multi-map registration may leave already-written content-addressed payload files unreferenced on disk; the previous manifest, referenced payloads, live state and history must remain intact.
- Erasing every painted pixel keeps the map, its origin, extent and resolution for later strokes. Erasing does not remove the map; explicit Reset Paint returns the target to the unpainted state and allows a new density.
- Reset Paint remains available from the Inspector for a target with stored paint even when its current shader is unlayered or the target cannot enter paint mode.
- Stored environment part paint whose part is no longer live (for example after a layer reload or re-export) or is an ambiguous twin remains recoverable (Retry Load or Reset Paint) from the environment layer Inspector by its stored identity; painting still requires a unique live visible target.
- While a paint stroke is in progress, undo/redo and scenario registration are refused, external polling is suspended for the whole stroke and resumes against the latest file after completion or cancellation, and any operation that could capture, replace or invalidate the target or its owning layer/settings (including delete, duplicate, layer/scenario reset or fork and other editor/MCP edits) cancels the stroke before executing so the active draft never enters another command's captured state; editor and MCP entry points follow the same policy.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** The project shader library MUST support a layered surface with one required base, either Imported or a named project texture, and one to four enabled project texture layers. Each project texture use, including a project-texture base, has its own positive finite repeat size in metres; an imported base has no repeat setting and preserves the model’s original mapping. The definition chooses PBR or cel lighting for the whole surface.
- **FR-002** The authored type MUST provide exactly four distinct optional slots named Red, Green, Blue and Alpha. Each accepts at most one texture layer. Duplicate, unknown and fifth channels MUST be rejected on input. Empty slots MUST NOT shift later channels. Clearing the last enabled slot requires switching to an unlayered surface. The base consumes no channel.
- **FR-003** The Shaders panel and project S-syntax MUST support the same definitions. Authors MUST be able to inspect the effective base and layers, edit the shared definition and assign it through existing layer, part, prop and material-slot inheritance. Texture use listings, rename, deletion protection, validation, undo and automatic persistence MUST include every base and layer reference.
- **FR-004** Only opaque static geometry MAY use a layered surface. Apply eligibility checks to the effective assignments, respecting overrides. Reject known incompatible changes atomically with the affected location. Diagnose unavailable or incompatible targets on load without rewriting references. Existing actors, windows and unlayered surfaces MUST retain their behaviour.
- **FR-005** At zero coverage the base MUST match the corresponding unlayered surface under the same lighting. Imported bases preserve each material's original texture coordinates, factors and maps. Project textures MUST retain their existing local metric tiling, independent of paint extent, density and mesh texture coordinates.
- **FR-006** The four stored weights MUST be nonnegative and total at most 100%. Painting with effective strength s from 0 to 1 scales all four previous weights by (1 − s), then adds s to the selected channel. This includes dormant weights at touched points. Erasing scales only the selected weight by (1 − s). Each layered slot treats its disabled channels as contributing no weight, so the base supplies the fraction left after summing that slot's enabled weights. Because painting scales all four weights, painting one channel can reduce coverage in other enabled channels of the same target, including in a layered slot that disables the selected channel. Channel order has no effect. Blend material properties before lighting, including aligned normal detail, emission and, for PBR, roughness and metallic. Preserve existing omitted-map defaults. Cel ignores roughness and metallic. For cel, an imported base contributes the same albedo appearance as the corresponding unlayered imported cel surface, with no additional normal or emission beyond that surface; project-texture bases and enabled layers contribute their sampled normal detail and emission before lighting. Neither a texture's image alpha nor the Alpha paint channel changes opacity.
- **FR-007** Each standalone prop or placed environment part MUST own at most one independent splat map, even when it inherits a shader. Its layered slots share the same coverage by channel, interpreted through each slot's effective definition. The editor MUST identify the selected target, affected slots and each slot’s texture for the chosen channel before painting. Any channel enabled in at least one layered slot MUST be offered for selection. Before painting, the editor MUST identify which layered slots use the chosen channel and communicate that slots not using it are unaffected by that channel directly but can still lose coverage in their other enabled channels through proportional replacement. Different shader definitions on the same target MUST NOT create separate maps. Each stroke MUST stay on that one part or prop. Neighbouring parts, other props and unlayered slots MUST remain unaffected, even within the same environment layer or shared shader.
- **FR-008** An unpainted target MUST behave as zero coverage without a stored paint image. The first effective stroke establishes a non-repeating extent from the target's local XZ bounds across the whole part or prop. Preserve origin, extent, resolution and four coverage values per sample independently of shader and source images. A cancelled first stroke leaves no saved map. Erasing every painted pixel leaves the map, its origin, extent and resolution in place for later strokes; Reset Paint removes it and returns the target to the unpainted no-map state.
- **FR-009** Density is a per-target setting, defaulting to 32 samples per metre, adjustable before that target's map is created and fixed afterwards. Derive initial dimensions from the target's local XZ extents with physical scale applied, independently of world rotation and translation, at first paint, rounding up to at least one sample per axis. Limit the longest dimension to 4096 samples by reducing density proportionally on both axes. Show resulting dimensions and any reduction before painting. Later transforms MUST preserve the stored mapping and resolution.
- **FR-010** Paint mode MUST let authors select an eligible target and enabled channel by name, paint with that channel or erase its coverage, and adjust positive radius in world metres, strength and hardness. Show the outer footprint and full-strength core at the visible hit point before applying a stroke. Provide an in-viewport radius shortcut. Changing settings MUST update the preview immediately, apply from the next stroke and persist between strokes without modifying the project or undo history.
- **FR-011** A circular brush MUST retain its physical diameter on horizontal ground across different paint densities and non-uniform object scales, including rotated parts inside non-uniformly scaled layers. Radius defaults to one metre. Strength and hardness range from 0% to 100%. At full hardness the brush has a hard edge. Lower hardness progressively softens the edge. Full-strength painting and erasing reach full and zero coverage at the centre. Zero strength has no effect.
- **FR-012** During a drag, paint MUST appear by the next displayed frame, with continuous coverage between successive valid hits on the selected target. At each point, apply the strongest brush influence reached so far in this stroke (strength adjusted for falloff) to the weights at stroke start. Holding still or retracing the same path MUST NOT compound paint or erasure. Each new stroke starts from the previous result. The same stroke path and settings MUST give equivalent results across frame rates (compared at equivalent sampled paths; occlusion is evaluated only at sampled cursor positions, not interpolated brush centres). Painting MUST NOT also select, move or transform objects.
- **FR-013** Each completed, effective stroke MUST create one unified undo step. Undo and redo restore exact prior and resulting coverage on the selected target. Undoing the stroke that first created a target's map MUST remove the map entirely, returning the target to the unpainted no-map state; redo MUST recreate it with the same origin, extent, resolution and coverage. Escape, explicitly changing selection or leaving paint mode mid-stroke MUST cancel the entire stroke. Misses, unchanged strokes and cancellation MUST create no history entries or project writes.
- **FR-014** Editing a shared layer MUST update all its visible uses without changing painted values. Replacing a texture MUST apply the new texture to the existing coverage on every placement using that definition. Removing a channel or changing shaders MUST preserve stored weights by channel through registration and reopening. Each slot ignores its disabled channels and reuses their remaining coverage when re-enabled. Subsequent paint strokes can still replace dormant weights where they touch, following FR-006. Duplicating a placement MUST produce independently editable paint. Changing placement names, visibility, zones or loaded state MUST preserve ownership.
- **FR-015** Registration MUST capture placement paint and mapping with the scenario and MUST be one undoable step on the shared undo history. Paint-stroke undo and redo MUST change only the live scene's paint and leave registered paint intact. Undoing or redoing a registration MUST restore the scenario's previous or resulting registered paint while leaving the live scene's current paint unchanged. Later local edits and automatic shared-definition saves MUST leave registered paint intact until explicit re-registration. Reopening MUST restore the registered values. Source models and project texture images MUST remain untouched.
- **FR-016** Invalid references, mappings or unreadable paint MUST identify the target and reason. Reject invalid edits or external reloads without displacing accepted work or history. On opening, retain damaged references with a visible diagnostic and block registration of unresolved paint. Damaged paint MUST offer recovery: restore the missing or unreadable paint data, or explicitly discard the damaged reference with Reset Paint and start again. Restoring valid data MUST clear the diagnostic without displacing accepted work or history. An explicit Retry Load action MUST re-read and validate the referenced payload on demand, restore its appearance and preserve current history and unregistered work without introducing filesystem watchers. Discarding MUST unblock registration once no unresolved paint remains; undo restores the prior state, including the diagnostic if the damage remains. A failed stroke or registration MUST preserve the last valid state and report the failure.
- **FR-017** The target's Inspector MUST provide an explicit Reset Paint action whenever the target has a stored map, regardless of its current shader, layered eligibility or paint-mode availability; paint mode MAY also offer it. Reset Paint removes the map entirely, returning the target to the unpainted no-map state and allowing a new density before the next first stroke. Reset Paint MUST create one undo step; undo restores the previous map with its origin, extent, resolution and coverage, and redo removes it again. Reset Paint on a target with damaged paint MUST discard the damaged reference.

### Key Entities

- **Layered shader** — shared base, lighting choice and four named channel slots with texture choices and repeat sizes.
- **Splat map** — placement-owned coverage for four channels, with a persistent local footprint and resolution. Weights represent material shares at each point.
- **Paint target** — one placed prop or environment part, including its effective layered material slots.
- **Brush stroke** — one reversible gesture on one channel on one selected target.
- **Registered paint** — the version of a target's coverage and mapping captured by a saved scenario.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** An author with a courtyard and grass texture already available can paint and erase grass entirely in the editor without preparing a mask, editing the manifest or restarting. All unpainted reference areas match the original under both lighting choices.
- **SC-002** Four separate marks and one overlapping patch demonstrate all four channels plus the base. A 50% stroke over a different fully painted material yields equal shares within one percentage point in either channel order. A full-strength stroke replaces all prior coverage at its centre. Undo restores the prior mix. Local strokes leave the second placement unchanged. Replacing, removing and restoring a shared channel texture without intervening strokes changes zero stored weights on either placement. A shared map whose slots enable different channels follows proportional replacement across slots, and the editor identifies those indirect effects before painting.
- **SC-003** On a 20 × 10 metre field at default density the map measures 640 × 320; rotating or translating the field before first paint leaves those dimensions unchanged. On horizontal targets at two different densities, including one scaled twice as far on X as Z, a hard brush of radius 1 metre paints a 2 metre diameter along both axes within one paint sample per edge.
- **SC-004** A straight 5 metre drag at 30 and 60 displayed frames per second leaves no gaps and matching coverage within one percentage point at the same sample positions. Both runs show changes during the drag and take one undo to reverse. At the centre of an initially bare patch, a 50% stroke held still and retraced stays at 50%. Two more separate strokes reach 75% and 87.5% respectively, within one percentage point. A single 50% erase stroke halves the remaining coverage even when retraced.
- **SC-005** After ten strokes, ten undos and ten redos, all four channels match the completed result exactly. A cancelled stroke, a miss and five idle frames add zero edits or writes. Erasing every painted pixel keeps the map's extent and resolution; Reset Paint is one undo step that returns the target to unpainted and allows a new density.
- **SC-006** Across two registered scenarios, a duplicated prop, a layer reload, a zone round trip and a project reopen, every target retains its expected coverage and extent. Undoing and redoing a re-registration swaps the scenario's registered paint while the live scene keeps its current paint. No source asset changes.
- **SC-007** Invalid channel definitions, missing paint, a rejected reload and a failed registration each produce an actionable diagnostic. Damaged paint can be restored or discarded with Reset Paint to unblock registration. The last valid saved scenario survives all four cases.
- **SC-008** Drag from one selected part onto an adjoining part with the same shader and back. The neighbour receives zero coverage changes and no new map. No line bridges the missed region on re-entry. One undo restores the selected part to its pre-stroke state. Within that part, painting across two differently shaded layered slots creates exactly one shared map and leaves unlayered slots visually unchanged.

## Assumptions

- This feature builds on Sugoi's project shader and texture libraries, unified undo history and scenario registration. Shared definitions refer directly to texture resources. Nested layered surfaces, independent lighting per channel and shader-to-shader references are deferred.
- Initial painting targets ground-like surfaces. Local XZ projection cannot separate stacked faces within a single part. Arbitrary mesh unwrapping, wall painting and strokes spanning multiple parts or props are deferred.
- 32 samples per metre, the 4096-sample limit and an initial one-metre radius are proposed defaults. Manual remapping and resizing existing paint are outside this feature.
- Grass here means a painted ground material. Future grass placement can use the same independent coverage. Generating blades, water rendering and runtime painting are outside this feature.
