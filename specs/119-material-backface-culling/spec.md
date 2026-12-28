# Feature Specification: Per-material backface culling

**Feature Branch**: `119-material-backface-culling`

**Created**: 2026-12-28

**Status**: Draft

**Input**: Respect the authored sidedness of static materials in Sugoi. Reduce unnecessary rendering work on solid Midori School objects while preserving surfaces players need to see from either side.

## Clarifications

### Session 2026-12-28

- Q: When frame times are compared before and after backface culling in the library, gym, and courtyard, what result should count as passing validation? → A: Proven backface rejection with no reproducible frame-time regression; no fixed percentage speedup is required, and median/p95 deltas are reported even when neutral.
- Q: When a material's `doubleSided` value is malformed, should the whole asset fail to load or should only that material fall back? → A: Fail the entire asset load with a diagnostic naming the asset and material; other assets remain usable.
- Q: For the 122 candidate school materials, who gives the final approval before each material is changed to single-sided in the assets? → A: The implementation proposes dispositions after geometry checks and matched visual verification; the author signs off the approved set before source/export changes.
- Q: For approved school materials, should this feature update the maintained Blender source files and re-export the glTF assets, or only modify the exported glTF files? → A: Update the maintained Blender sources and re-export the eight school assets in this feature, then verify after a fresh export and reload.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Control which faces players see (Priority: P1)

An artist places a closed book beside a thin sheet of paper. The book's outer faces should be visible from outside. The paper must remain visible from either side. The artist can choose this independently for each material, even on one object.

**Why this priority**: Sugoi currently draws both sides of every static surface. Authors need predictable control before changing the school assets.

**Independent Test**: View a sample object with adjacent single-sided and double-sided panels from the front and back in the editor and in play.

**Acceptance Scenarios**:

1. **Given** explicit single-sided and double-sided panels, **when** viewed from the front, **then** both appear with their authored materials. **When** viewed from behind, **then** only the double-sided panel appears.
2. **Given** an omitted sidedness declaration or an unassigned material, **when** viewed from behind, **then** the default single-sided face is hidden.
3. **Given** a malformed declaration, **when** the asset is loaded, **then** the author receives a diagnostic identifying the asset and material.
4. **Given** a regular and a mirrored placement of a single-sided solid, **when** the player walks around them, **then** exterior faces remain visible on both and their interior backs are hidden.

### User Story 2 - Preserve rooms during exploration (Priority: P1)

A player walks through a doorway, views the courtyard through glass and looks back from outside. Foliage, panes and room interiors retain their intended appearance as nearby rooms load and unload.

**Why this priority**: A missing wall, hedge or window can expose the unfinished parts of a level.

**Independent Test**: Traverse a small room with a solid frame, cutout leaves and overlapping transparent panes. Repeat after hiding, restoring, unloading and reloading the room.

**Acceptance Scenarios**:

1. **Given** opaque, cutout and blended surfaces in both sidedness modes, **when** viewed from opposite sides, **then** each honours its own sidedness while visible surfaces retain their cutouts, transparency order, lighting and emissive areas.
2. **Given** several instances sharing a mesh, **when** one is mirrored, hidden or streamed out, **then** the other instances retain their intended facing and visibility. Reloading restores the original result.
3. **Given** a surface whose back is hidden, **when** the user selects it or tests collision from either side, **then** picking and collision results match the previous behaviour.

### User Story 3 - Reduce work in Midori School (Priority: P2)

A scene author can identify which school materials are safe to change, verify the result and distinguish an actual rendering improvement from a change in asset metadata.

**Why this priority**: The [material audit](material-audit.csv) found 409 double-sided material entries across eight exports. Only 122 passed the initial geometry checks for every use.

**Independent Test**: Compare the same views before and after the proposed asset changes, with the same loaded rooms, camera positions, lighting and display settings.

**Acceptance Scenarios**:

1. **Given** the audit, **when** each candidate is checked against its current geometry and viewed from accessible directions, **then** approved materials are single-sided in the source and export. Any rejection records an affected object and reason.
2. **Given** one material shared between a closed prop and an open surface, **when** the school is updated, **then** the shared material remains double-sided and both objects retain their appearance.
3. **Given** the same school walkthrough with and without the changes, **when** results are compared, **then** the reviewer can see which materials changed, whether any surfaces disappeared, and how rendering work and frame times changed.

### Edge Cases

- A mirrored parent and mirrored child cancel each other's reversal. A collapsed placement has no reliable front direction and must not change the facing of other instances.
- A transparent surface can be single-sided. An opaque surface can be double-sided. Neither property implies the other.
- A room wall may be intended for viewing from inside. A shared material may cover a door and a thin sign. An open edge alone cannot establish author intent.
- A re-export can reorder material indices or reuse names. Recheck the asset, material and affected objects before applying a recorded decision.
- Existing non-school assets may rely on the previous behaviour when the declaration was omitted. Review these for visible regressions before release.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Sugoi MUST honour the glTF material's doubleSided declaration for static environments, room layers and props in both editor and play. True shows both sides. False, an omitted declaration or the default material shows only the front.
- **FR-002**: An invalid sidedness value MUST fail the entire asset load and produce a load error identifying the asset and material. Valid neighbouring assets MUST remain usable.
- **FR-003**: Facing MUST follow the authored front of each placed surface after all parent and instance transformations, including mirrored (negative-scale) placements. A collapsed instance MUST have no effect on other instances.
- **FR-004**: Sidedness MUST apply independently to each material on a multi-material object, including repeated instances. Opaque, cutout and blended appearance, transparent ordering, visible-side shading and emissive masks MUST be preserved.
- **FR-005**: Layer visibility, proximity changes, scene switches and reloads MUST preserve sidedness. Hidden or off-screen geometry MUST remain excluded. Collision, selection, actor rendering and interface behaviour MUST remain unchanged.
- **FR-006**: The school rollout MUST review the 122 initial candidates. Confirm that every use is still opaque, closed and consistently outward-facing. The implementation proposes dispositions after geometry checks and accessible-view verification, recorded by asset, material and affected objects; the author signs off the approved set before any source or export changes.
- **FR-007**: Only approved candidates MAY change in this rollout. The 57 mixed-use entries and 230 other review entries MUST remain double-sided. Preserve glass, foliage, thin sheets and any surface needed from both directions. Preserve geometry, textures, layer placement and streaming settings.
- **FR-008**: Approved decisions MUST be made in the maintained Blender sources and exported to the school glTF assets as part of this feature, then verified to survive a fresh re-export and reopening the scenario. An outdated or ambiguous audit match MUST be deferred and reported.
- **FR-009**: Validation MUST compare rendering work and frame times against the original double-sided scene under matched conditions. Report regressions and distinguish submitted triangles from faces actually rejected. A material flag alone is insufficient evidence of savings. Validation passes when backface rejection is demonstrated and no reproducible frame-time regression remains; no fixed percentage speedup is required.

### Key Entities

- **Static material** — The surface appearance and authored choice of visible sides shared by one or more objects.
- **Placed surface** — The portion of an object using a material, with its final orientation and visibility in the scene.
- **Audit decision** — An asset and material reference, the objects checked, the outcome and the reason for any exception.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: All front and rear visibility checks pass for both explicit choices and the default, across opaque, cutout and blended examples, including ordinary, mirrored and twice-mirrored placements. All invalid examples report their source.
- **SC-002**: All 409 audited entries are accounted for. All 122 candidates have a recorded disposition. Zero changes occur outside the approved set. Every approved choice survives a fresh export and reload.
- **SC-003**: Matched views covering the base school and all seven streamed layers show zero unintended missing surfaces or transparency regressions after two complete unload and reload cycles. Picking and collision checks match baseline results. Include a non-school prop with omitted sidedness.
- **SC-004**: A controlled view of a single-sided panel from behind contributes zero visible samples while the double-sided control remains visible. At least one matched school view demonstrates reduced backface work on approved solids. Passing validation requires that rejection is demonstrated with no reproducible frame-time regression; neutral results are acceptable and no fixed percentage speedup is required. Record median and 95th-percentile frame times over three warmed runs per configuration for the library, gym and courtyard, including any slowdown.

## Assumptions

- This supersedes only the blanket double-sided assumption in [spec 116](../116-transparent-materials/spec.md). Existing transparency, camera visibility and layer streaming rules still apply.
- The audit is a baseline for review. It counts material entries per export and triangles across instances. Its figures do not predict frame-rate gains. Recheck the current files if the audit has drifted.
- The school rollout covers Midori School, Midori Pool, Classroom, Infirmary, Art Room, School Restrooms, School Library and Gymnasium. Source files and the matching scenario must be available for final acceptance.
- Tree simplification, texture compression, material splitting, mesh repair, new editor controls and changes to character rendering are outside this feature. No texture-memory saving is assumed.
