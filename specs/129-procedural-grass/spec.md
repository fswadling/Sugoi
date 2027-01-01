# Feature Specification: Procedural grass rendering

**Feature Branch**: `129-procedural-grass`

**Created**: 2026-12-31

**Status**: Draft

**Input**: Let authors paint dense, stylised, wind-swept grass on existing surfaces. Grass can borrow its colour from the ground and use the same paint controls as other shader settings. Exclude character interaction.

## Clarifications

### Session 2026-12-31

- Q: How should grass determine which surfaces are eligible for growth? → A: Each shared grass shader has a configurable maximum slope, defaulting to 60°.
- Q: Which direction should grass blades grow on sloping surfaces? → A: Blades grow predominantly skyward with a slight lean towards the surface normal.
- Q: Where should wind direction and strength be configured? → A: Each zone controls wind direction, speed and strength. Each grass shader controls its response.
- Q: How should grass density and visual quality adapt as the camera moves further away? → A: The engine adjusts detail automatically with distance using one global Low, Medium, High or Ultra grass quality setting.
- Q: What performance target should grass rendering aim to achieve? → A: Target 60 FPS at 1920 × 1080 on High on the development machine in a 100 × 100 m meadow at 400 nominal blades/m².
- Q: How are imported, project-textured and texture-blended shared surfaces represented for grass? → A: Grass attaches to the shared layered surface (Specs 124–128). Imported and project-textured ground use its imported-base/project-base cases and texture-blended ground uses its texture layers; a plain shared shader is converted to a layered surface (Spec 128 permits texture-free layered surfaces).
- Q: Are percent-valued grass controls stored as percentages or normalised values? → A: Curvature, variation and wind response are stored and manifested as normalised 0–1 values (including painted endpoints) and displayed as 0–100% in the editor.
- Q: Is the global grass quality setting persisted with the project? → A: No. Low, Medium, High and Ultra are session/runtime state (default High), not authored project data or manifest fields; the reference benchmark records the selected level.
- Q: How can an author remove grass configuration entirely after enabling it? → A: Enable, Disable and Remove are distinct operations. Disable stops rendering and preserves settings/paint. Remove releases grass settings and channel consumers while preserving stored paint, converts a grass-only layered surface back to its equivalent imported/texture surface and is undoable; only removing grass permits switching away from a layered surface.
- Q: How does next-frame painting feedback work when grass patches are generated lazily? → A: Patches intersected by the active brush are prioritised for generation/update ahead of background streaming and update by the next displayed frame within the interactive memory/generation budget. If a stroke's affected patches exceed that budget, resident/visible portions update next frame and the remaining brush-affected patches complete progressively in deterministic brush-distance order ahead of background streaming.
- Q: How do shared edits that activate previously uncached grass update visible uses? → A: They use the same interactive/progressive rule as painting: resident patches update by the next displayed frame, and patches newly made non-zero by the edit (for example changing constant density from zero to positive across a large meadow) are prioritised for generation using the interactive budget. If activation exceeds that budget, the affected visible/resident portion updates next frame and the remaining newly eligible patches complete progressively in deterministic distance order ahead of background streaming.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Paint a meadow on an imported surface (Priority: P1)

An author selects a hill, enables grass on its shared shader and paints where it grows. The original ground remains visible between blades. The author can clear a path without changing the ground material.

**Why this priority**: An author can create a meadow using just the imported model and the familiar paint tool.

**Independent Test**: Use two placements of a sloped, textured model with the same shader and no project textures. Bind density to an Independent channel with zero density at zero coverage. Paint one placement and erase a path through it.

**Acceptance Scenarios**:

1. **Given** grass is disabled, **When** the author enables it with positive constant density, **Then** visible blades grow on eligible faces without requiring a texture selection or a paint stroke.
2. **Given** density is painted from zero, **When** the author paints one placement, **Then** blades appear on the painted surface by the next displayed frame and the other placement remains bare.
3. **Given** a painted patch, **When** the author fully erases its centre, **Then** that area returns to bare ground. Undo and redo restore the corresponding root locations and leave unrelated paint intact.
4. **Given** an assigned surface with grass, **When** the author disables grass and enables it again, **Then** the underlying surface remains intact throughout and the same meadow returns.

---

### User Story 2 - Shape a field using existing paint (Priority: P1)

An author paints short verges and tall areas within one meadow. On another surface, the author wants grass to follow a meadow texture and recede as a dirt path is painted.

**Why this priority**: Reusing paint lets authors choose whether vegetation and ground textures change together.

**Independent Test**: Paint density and height separately on one surface. On a second surface bind density to the same Blend channel as a meadow texture, then paint a competing dirt texture.

**Acceptance Scenarios**:

1. **Given** constant positive density and height ranging from 0.10 m to 0.70 m, **When** height coverage is 50%, **Then** the nominal height is 0.40 m and the roots stay in place.
2. **Given** density and height read the same channel, **When** the author paints it, **Then** both respond to the same coverage using their own endpoints.
3. **Given** meadow texture and density share a Blend channel with density starting at zero, **When** dirt fully replaces meadow, **Then** grass disappears there. Painting a separate Independent height channel leaves the texture mix unchanged.
4. **Given** a part with several material slots, **When** only one effective shader enables grass, **Then** only faces using that shader grow blades, even where the paint map covers other slots.

---

### User Story 3 - Art-direct colour, lighting and wind (Priority: P2)

An author wants the grass to read as a continuous, softly lit landscape with broad moving gusts, visible individual blades up close and colour that follows painted terrain.

**Why this priority**: Coherent motion and shading give a large field its stylised appearance.

**Independent Test**: Use adjacent patches on a slope with distinct imported and project colours. Change their blend, switch colour modes and vary wind response while watching the same area up close and from across the field.

**Acceptance Scenarios**:

1. **Given** surface colour is selected, **When** the ground texture or its blend changes, **Then** the blades pick up the resulting colour at their roots without repainting or relocating them.
2. **Given** a ground colour change, **When** comparing tinted and custom grass, **Then** tinted grass follows the changed ground through its tint and custom grass keeps its chosen base colour.
3. **Given** neighbouring patches under directional light, **When** wind passes across them, **Then** broad waves cross the boundary, tips move more than roots and lighting follows the slope without random flashes from individual blades.
4. **Given** no wind, curvature or variation, **When** comparing level ground with a 40° slope, **Then** blades on level ground point straight up and blades on the slope lean more than 0° and less than 20° from vertical towards the surface normal.
5. **Given** zero wind response on part of the field, **When** neighbouring blades sway, **Then** the zero-response blades remain still.
6. **Given** two grass shaders in one zone and a second zone using the same shaders, **When** the author reverses the first zone’s wind and increases its speed, **Then** gusts cross both patches in the new direction more quickly while the second zone stays unchanged. Setting the first zone’s strength to zero stills both patches.

---

### User Story 4 - Keep the meadow stable through editing and playback (Priority: P2)

An author can travel across a large field, edit a shared shader, reload a scenario and recognise the same painted landscape in play.

**Why this priority**: Dense vegetation must remain practical to edit and predictable across distance and scene changes.

**Independent Test**: Follow a repeatable camera route through a field, away from it and back. Hide, unload and restore the layer. Register and reopen the scenario, then repeat the route in playback.

**Acceptance Scenarios**:

1. **Given** a field in view, **When** the camera recedes and returns, **Then** detail reduces progressively toward the ground surface and the near view restores the same roots without visible bands of sudden change.
2. **Given** a placement is hidden, unloaded or removed, **When** its ground leaves the scene, **Then** no detached grass remains. Restoring it restores the authored distribution.
3. **Given** several placements using one shader, **When** the author changes blade width, **Then** all visible uses update together. Undo, redo and reopening the registered scene preserve their distinct paint.
4. **Given** an invalid shared edit or external reload, **When** validation fails, **Then** the author sees the affected shader and reason, and the previous scene, paint and history remain available.
5. **Given** several grass shaders in different zones, **When** the user cycles through all four global quality levels and returns to the original level, **Then** all fields follow the selected level and the original view returns with unchanged paint, shader settings and root positions.

### Edge Cases

- Zero density produces no blades. An absent map supplies zero coverage to painted settings. A nonzero lower endpoint still applies.
- With the default limit, a 60° face is eligible and a 61° face is excluded. Raising the limit to 65° makes both eligible without repainting. Degenerate faces, vertical walls and undersides remain excluded. A root on an eligible triangle stays attached under placement rotation, translation and scaling.
- A fully occupied paint map permits reuse of an existing channel. Adding a fifth channel fails without changing any existing assignment.
- Missing, ambiguous or unloaded parts retain their paint and follow existing recovery and role validation rules. Damaged paint must remain distinguishable from zero coverage.
- A blade may extend into view while its root lies outside the camera frame. Wind and camera movement must not clip the visible tips at patch boundaries.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** Authors MUST be able to enable, configure and disable one optional grass effect on a shared static PBR or cel surface for environment parts and props. Imported, project-textured and texture-blended ground MUST work without a dedicated grass texture. Existing shader assignments and material-slot inheritance determine eligibility. Disabling grass MUST preserve its settings, the surface and stored paint.
- **FR-002** Authors MUST be able to set a maximum slope per shared grass shader in the editor and manifest, defaulting to 60°. Only upward-facing triangles whose slope from horizontal is at or below this limit after placement transforms are eligible. Grass MUST consist of opaque, double-sided, tapered geometric blades with configurable height, width and curvature. Roots MUST lie on eligible surface triangles, distributed by surface area in world units. Before curvature, variation and wind, blades MUST grow vertically on level ground. On slopes their resting direction MUST lean towards the surface normal while remaining closer to world up than to that normal. Placement transforms MUST carry the field with the ground. Hidden, unloaded, removed and ineligible surfaces MUST produce no visible grass.
- **FR-003** Density (blades per square metre), height and width (metres), curvature, variation and wind response MUST support Constant and Painted values in both the shared shader editor and symbolic manifest. Authors MUST see units and permissible ranges. Density MUST allow zero, dimensions MUST be positive, and curvature, variation and wind response MUST support 0–100%. Reject non-finite and out-of-range values.
- **FR-004** Grass MUST use the existing four named channels, placement mapping, brush, erase and stroke rules from Specs 127–128. A grass setting alone MUST make its channel paintable. Each painted setting MUST interpolate between its own numeric endpoints at the root, including descending ranges. Multiple settings and textures MAY consume one channel. Reading coverage MUST leave all stored weights unchanged.
- **FR-005** For unchanged geometry, placement, density, global quality and viewing distance, blade roots MUST remain repeatable across frames, reloads and editor/playback transitions. Increasing density MUST retain existing roots and add others up to the supported limit. Changes to height, width, curvature, colour or wind MUST keep root locations fixed. Variation MUST control repeatable differences in blade shape, orientation and local grouping.
- **FR-006** Authors MUST be able to select surface colour, tinted surface colour or custom colour. Surface colour MUST follow the ground's blended colour at each root before lighting, including imported material factors. Tint MUST multiply that colour. Custom colour MUST be independent of the ground. The grass effect MUST leave the ground's own shading unchanged.
- **FR-007** Grass MUST have darker roots, lighter tips, soft stylised light transitions informed by the supporting surface, and a warm response to backlighting. Neighbouring blades on a uniform slope MUST respond coherently to sunlight, including on PBR ground.
- **FR-008** Authors MUST be able to edit wind direction, speed and strength per zone in the editor and symbolic manifest. Direction and speed control gust travel. Strength controls bending, scaled by each shader’s constant or painted wind response. Zero zone strength MUST stop all grass motion in that zone. Wind MUST produce moving field-wide gusts, smaller local movement and subtle tip flutter. Equally exposed adjacent surfaces MUST share the same gusts. Roots MUST remain anchored and zero wind response MUST stop all wind movement.
- **FR-009** The engine MUST automatically manage distance-based detail for all zones and shaders using a global grass quality setting with Low, Medium, High and Ultra levels. Higher levels MUST retain more detail or extend its visible range. Changing quality MUST preserve authored density, paint and the positions of retained roots. Grass MUST reduce detail and density progressively with distance, maintain apparent coverage during thinning, and fade into the ground at long range. Grass outside the visible area MUST be excluded from drawing while accounting for blade height and bending. Camera movement MUST NOT reshuffle visible roots or expose abrupt patch boundaries.
- **FR-010** An accepted zone wind change, shared edit or effective stroke MUST update visible uses by the next displayed frame; where a stroke or a shared edit activates more previously uncached grass patches than the interactive generation budget, the affected visible/resident portion MUST update by the next displayed frame and the remaining affected patches MUST complete progressively in deterministic brush-distance/distance order ahead of background streaming (as recorded in the Clarifications). A stroke MUST affect only its target. Cancelling, undoing and redoing edits MUST restore the matching settings and paint. Duplication, registration, streaming, manifest round-trip and playback MUST preserve zone wind, shared settings and independent placement paint.
- **FR-011** Grass MUST participate in existing shader and paint validation across live and registered uses. Missing channels, incompatible assignments, unsafe role conversions and unsupported surfaces MUST give actionable diagnostics. Rejected operations MUST preserve accepted work and history. Damaged paint MUST retain its reference and support Retry Load and Reset Paint. Grass MUST NOT reinterpret missing or damaged data as a successfully recovered map.

### Key Entities

- **Zone wind** — Direction, travel speed and strength shared by all grass in one zone.
- **Grass effect** — Shared appearance, growth and motion controls attached to a surface shader.
- **Grass setting** — A named control with units and a constant value or a painted range. Colour choices are shared settings.
- **Grass-bearing placement** — A part or prop whose effective surface, geometry, transform and local paint determine where blades appear.
- **Blade root** — The stable point on a surface where a blade takes its paint values, ground colour and orientation.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** An author can paint and erase a meadow on an imported model using one shared shader, one channel, zero new texture resources and the existing paint tool. The second placement remains unchanged.
- **SC-002** With variation off, test coverage at 0%, 50% and 100% yields the expected nominal settings within one paint step. In a fully visible 10 × 10 m plot at full detail, observed density is within 5% of the requested positive density at 100 and 400 blades/m². Zero density yields zero blades.
- **SC-003** In three repeats of the same camera route, the same near-view roots return every time. At matched viewpoints, quality and wind time, editor and playback agree on distribution, colour and motion. Visual review of a slope, a painted path and adjacent patches finds no floating roots, wind seams or abrupt distance bands.
- **SC-004** Across imported, project and blended ground, all three colour modes pass Story 3's colour checks. A change to the ground colour reaches surface-derived grass within one displayed frame. Custom grass keeps its chosen colour.
- **SC-005** Target 60 FPS at 1920 × 1080 with grass quality set to High on the development machine. During a 60-second traversal of a 100 × 100 m meadow at 400 nominal blades/m², at least 95% of frames finish within 1/60 second (approximately 16.67 ms). Record the camera route, hardware and quality settings for repeatability.
- **SC-006** After undo, redo, layer unload/reload and a registered project round-trip, all authored values and paint samples match the expected state. Each rejected edit in the edge-case tests adds zero history entries and changes zero stored samples.

## Assumptions

- Specs 124 and 126–128 supply shared shaders, texture resources, paint maps and numeric bindings. Existing projects without grass keep their appearance. No separate grass map or painting mode is needed.
- Existing paint projection and overlapping-surface limitations still apply.
- Surface colour is the default. Numeric grass settings use explicit endpoints because imported materials provide no original blade dimensions. The editor can offer a density preset from zero to 400 blades/m².
- The 5% full-detail density tolerance is an assumed acceptance threshold. Planning will document the development machine and benchmark route and choose distance thresholds, blade detail and distribution techniques. The agreed rendering direction is GPU-generated grass.
- Character and object interaction, displacement trails, cutting, dedicated grass shadow casting, flowers, additional vegetation types, wind effects on other scene elements and a separate paint-editor redesign are outside this feature.
