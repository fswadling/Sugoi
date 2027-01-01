# Feature Specification: Configurable grass colour contrast

**Feature Branch**: `main` (feature directory `131-grass-colour-contrast`)

**Created**: 2027-01-01

**Status**: Draft

**Input**: Pull the colour contrast settings out of the grass shader's hard-coded constants and make them configurable in Sugoi's shader section.

## Clarifications

### Session 2027-01-01

- Q: Which hard-coded grass constants should become editable in the Shaders panel's Grass section in this feature? → A: The full colour-and-shading set (clump colour contrast, backlight strength and tint, sparse/dense root darkening, tip lightening, smooth-style minimum direct light, banded-style band thresholds and softness) plus the blade-lean and slope-bias lighting-shaping values from the directional lighting feature.
- Q: Should a project file that contains no values for the new settings — as every pre-change project does — load with the documented defaults or be refused? → A: A project saved before this feature loads the documented defaults; a newer-format project whose grass definition is missing one of the settings is refused.
- Q: Should the clump colour contrast apply to all three grass colour sources (surface, tinted surface and custom colour), or only to some of them? → A: It applies to whichever colour source is active: surface, tinted surface and custom colour.
- Q: Should the Grass section offer a way to restore the contrast settings to their defaults, or rely on dragging and undo to get back? → A: One "Reset contrast to defaults" action restores every contrast and lighting-shaping value in a single undo step, leaving colour mode, tint, custom colour and the existing grass settings untouched.
- Q: Should the new grass contrast settings also be changeable through the project's agent/MCP authoring interface, or only through the Shaders panel in the editor? → A: Editor only, in the Shaders panel's Grass section, matching existing shader-definition editing.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Tune how strongly grass clumps differ in colour (Priority: P1)

A scene author opens a grass-capable shader definition in the Shaders panel, finds a colour contrast group in its Grass section, and changes how much neighbouring clumps of grass differ in brightness. The live scene updates as they drag, so they can dial the field's patchy look up or down without editing the engine. The choice belongs to that shared definition and every placement that uses it.

**Why this priority** — Today the amount of clump-to-clump colour contrast is baked into the grass shader, so an artist cannot make a meadow read calmer or punchier at all. This is the direct ask and the smallest slice that delivers a visible, testable result.

**Independent Test** — Place two grass surfaces side by side: one using the definition being edited, one using a second grass definition. In fixed light, fixed wind and equal density and height, set the colour contrast to its minimum, then to its maximum. The edited surface's clumps go from uniformly coloured to clearly banded, while the other surface does not change.

**Acceptance Scenarios**:

1. **Given** a grass definition at its defaults, **when** the author lowers the contrast between neighbouring clumps, **then** neighbouring clumps at equal light, height and density become more alike in colour; **when** they raise it, **then** the brightness difference between neighbouring clumps grows monotonically, by the next displayed frame.
2. **Given** the same definition used by a surface in the active zone and a surface in another zone, **when** the author edits the contrast, **then** both placements change together and a placement using a different definition is unchanged.
3. **Given** a drag that is released, **when** the author presses undo, **then** the previous contrast returns in one step, and redo reapplies it; setting a value equal to the current one creates no history entry and no project write.
4. **Given** a grass definition using custom colour, **when** the author changes the clump colour contrast, **then** the custom colour varies between neighbouring clumps in the same way as surface-derived colour does, and switching between the three colour sources keeps the contrast controls active.
5. **Given** an author has changed several contrast values, **when** they use Reset contrast to defaults, **then** every contrast and lighting-shaping value returns to its default in one undo step, while colour mode, tint, custom colour and the existing grass bindings stay as they were.

---

### User Story 2 - Tune the shading contrast from dark roots to luminous tips (Priority: P2)

The same author opens the same Grass section and adjusts the contrast between shaded and sunlit blades: how dark the sheltered roots go on sparse and dense grass, how much brighter the exposed tips are, the warm glow seen through backlit tips and its colour, how much direct sunlight counts at the least-lit angle, the brightness steps of the banded (cel) style, and how strongly leaning, clumped and slope-facing blades tilt the direction they are lit from. Dragging previews; releasing commits one undo step.

**Why this priority** — These values set the light-versus-shade contrast of the grass and already belong together, but they are currently frozen constants that no one can inspect or change.

**Independent Test** — With a still meadow and a low sun, adjust each control in turn; the described part of the grass (bases, tips, backlit tips, shaded clumps, and the direction light appears to strike leaning and clumped blades) changes in the expected direction by the next displayed frame, in both the smooth and banded styles.

**Acceptance Scenarios**:

1. **Given** a dense and a sparse strip of grass, **when** the author changes the sparse and dense root settings, **then** the visible bases darken or lighten in the expected direction while the tips remain brighter than the bases, and the ground is unchanged.
2. **Given** a low sun ahead of the camera, **when** the author sets the transmission strength to its minimum, **then** the warm glow on backlit tips disappears and the rest of the lighting stays the same; **when** they change the backlight colour, **then** only the glowing tips change colour.
3. **Given** the banded (cel) style, **when** the author moves the two band thresholds or their softness, **then** the size and edge softness of the brightness bands change while the three distinct brightness levels remain visible; **given** the smooth (PBR) style, **when** the author moves the minimum direct-light floor, **then** the darkest shaded grass lifts or deepens without affecting the brightest grass.
4. **Given** grass is disabled on the definition, **then** the controls remain visible and editable and the scene shows no grass; re-enabling shows the edited contrast.
5. **Given** a still meadow under oblique sunlight, **when** the author raises the curvature or clump lean response, **then** the brightness difference between blades leaning towards the sun and those leaning away increases while no blade moves; **when** they raise the slope response, **then** the sunlit side of a slope brightens relative to level ground while level ground stays unchanged.

---

### User Story 3 - Trust that the change is safe to share and reopen (Priority: P3)

An author refines the contrast of a shared definition, saves, reopens the project, registers a scenario, duplicates the definition and later opens a project made before the change. Everything round-trips, old projects look exactly as they did, invalid values are refused with a clear message, and changing contrast never rebuilds or moves the grass.

**Why this priority** — Shared, persisted authoring that quietly changes old scenes, drops values or regenerates blades would be worse than no control at all.

**Independent Test** — Save and reopen a project with edited contrast; compare before and after against a copy of an unedited pre-change project; duplicate the definition and check the copy; force an invalid value into the project file and reopen.

**Acceptance Scenarios**:

1. **Given** a project saved before this change, **when** it is opened, **then** every grass definition shows the documented defaults and the scene matches the pre-change appearance.
2. **Given** edited contrast values, **when** the project is saved, closed and reopened, **then** every value and the appearance are restored.
3. **Given** a definition with edited contrast, **when** it is duplicated, **then** the duplicate carries the same values and can be edited independently; **when** a scene using it is registered and later reopened, **then** it shows the definition's contrast values, as it does its colour mode and tint.
4. **Given** an out-of-range or non-numeric value, or a setting missing from a newer-format project, **when** the author opens it, **then** the offending definition and setting are identified, the load is refused, and the previously accepted scene and its history remain usable.
5. **Given** an author edits contrast while grass is visible, **then** blade positions, density, selection and resident grass data do not change, and the change appears by the next displayed frame without a regeneration stall.

### Edge Cases

- Contrast at its minimum: every clump at equal light, height and density has the same colour, and the patch scale and grouping controls have no visible effect.
- Contrast at its maximum: every clump's brightness multiplier stays within the allowed bounds (at least 0.125× and at most 1.625× its colour across every allowed brightness/contrast pair; 0.88..1.12 at the defaults), so no clump turns black or blows out to white.
- On level ground the slope response has no visible effect, because there is no slope to strengthen; the setting keeps its value.
- With every lean response at its minimum, blades are lit only by their supporting surface normal and the wind bend, so curvature and clumping stop changing the direction light strikes each blade.
- A definition without grass shows no contrast group; removing or enabling grass adds or removes the group.
- Editing a contrast value while a paint stroke is in progress cancels that uncommitted stroke, as every shared-definition edit does, without altering committed coverage; the edit appears by the next displayed frame.
- Values edited while a definition is used in more than one zone, by environment parts and by registered scenarios update all of them.
- Renaming a definition keeps its values; deleting a definition that is in use is refused as today.
- Editing only the smooth-style floor under the banded style (or only the bands under the smooth style) is allowed and has no visible effect until that style is used.
- Two grass definitions with different contrast values placed side by side each keep their own look.
- A project written in the new format cannot be opened by a build that predates the change; it is refused rather than partially read.
- A project from an earlier format loads the documented defaults once; after its first save in the new format, a grass definition missing one of the settings is refused.
- Resetting defaults while grass is disabled restores the values but leaves the grass disabled.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** The Shaders panel's Grass section for a grass-capable shared shader definition MUST expose the grass contrast settings — clump colour contrast, shading contrast and lighting-shaping — alongside the existing grass controls, labelled with their units and ranges, and MUST offer no contrast group for a definition without grass.
- **FR-002** The settings MUST be stored on the shared definition, so every placement using it — in the active zone, other zones, environment parts and registered scenarios — shows the same values by the next displayed frame, including undo and redo, while a definition with different values is unaffected.
- **FR-003** Clump colour contrast MUST be adjustable as: the average brightness of a clump, the contrast between neighbouring clumps, the size of the contrasting patches, and how much the colour patches follow the shared blade-shape grouping. The minimum contrast MUST make neighbouring clumps at equal light, height and density identical in colour; increasing it MUST increase the brightness difference monotonically. The contrast MUST apply to whichever colour source the definition uses — surface, tinted surface or custom colour.
- **FR-004** Shading contrast MUST be adjustable as: root darkening on sparse grass, root darkening on dense grass, tip lightening, the warm backlight glow's strength and colour, the minimum direct-light contribution of the smooth style, and the two band thresholds plus their softness for the banded style.
- **FR-005** The default values MUST reproduce the current appearance exactly; opening an existing project MUST show those defaults and require no repaint, asset or project edit; every placement with unchanged values MUST render as before in both lighting styles.
- **FR-006** Every value MUST be finite and within its documented range, and the cross-field ordering MUST hold: sparse root lighter than dense root, both roots darker than the tips, the lower band below the upper band, band softness smaller than half the band spacing, and the minimum direct-light contribution below the brightest direct light. An invalid edit MUST be refused, identify the definition and the setting, and leave the definition, history and project unchanged.
- **FR-007** Values MUST round-trip through the saved project. A completed edit MUST be one undoable step, a drag MUST preview live and commit once on release, an unchanged value MUST create no history entry or project write, duplication MUST copy the values, and a registered scenario MUST reference the shared definition and therefore show its values, as it does colour mode and tint. A Reset contrast to defaults action MUST restore every contrast and lighting-shaping value to its default in one undoable step and leave grass enablement, the painted bindings, MaxSlope, colour mode, tint and custom colour untouched; it MUST create no history entry or project write when every value already equals its default.
- **FR-008** Editing any of these settings MUST NOT change blade count, placement, density selection, wind motion or painted coverage, and MUST NOT rebuild grass placement data.
- **FR-009** Both the smooth and banded lighting styles MUST honour the settings they use; values that only one style uses MUST be preserved and editable regardless of the style currently in use.
- **FR-010** Loading a project file MUST fail with a message naming the definition and the setting when a value is invalid or non-numeric, or when a grass definition in a project that already declares the new format is missing one of these settings; the last accepted scene and its history MUST remain usable, and stored values MUST never be silently substituted, rescaled or clamped. A project saved in an earlier format MUST load with the documented defaults applied once and be written in the new format on the next save.
- **FR-011** These settings MUST NOT alter blade geometry (shape, curvature, height, width and taper) or the distance blend; changing any contrast or lighting-shaping value MUST affect only the grass's colour and brightness response and the direction each blade is lit from.
- **FR-012** The lighting-shaping values from directional grass lighting MUST be adjustable with the others: how much a blade's curvature, its clump grouping, per-blade variation and its supporting slope tilt the direction it is lit from.

### Key Entities

- **Grass contrast settings** — the authored values that belong to one shared shader definition: clump colour contrast, shading contrast and the lighting-shaping values, with documented defaults, ranges and ordering rules.
- **Grass-capable shared shader definition** — the existing shared definition whose Grass section carries the contrast settings and whose placements inherit them.
- **Placement** — any surface, prop or environment part, live or registered in a scenario, that displays grass using a definition and therefore adopts its contrast values without storing its own.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** Open a project saved before this change with grass in both lighting styles. Compare matched camera, light and wind-time captures before and after: no visible difference, and every grass definition shows the documented defaults for the contrast controls.
- **SC-002** On two side-by-side placements with equal light, height and density, the minimum contrast leaves neighbouring clumps within 5% of one another in brightness, and the maximum contrast produces a brightness ratio of at least 1.4 between the brightest and darkest neighbouring clumps (measured through the fragment stage's 2.2 gamma, at the contrast controls' full effect — independent of blade variation); intermediate values order monotonically. The ordering holds for every colour source (surface, tinted surface and custom colour).
- **SC-003** In both lighting styles, each Story 2 control changes its described region in the predicted direction within one displayed frame (bases, tips, backlit tips, shaded grass, band edges, and the brightness ordering of blades leaning towards and away from the sun), and setting the transmission, the minimum direct-light contribution or a lean response to its minimum removes that contribution.
- **SC-004** A released drag produces exactly one history step; undo and redo restore the previous and new appearance; committing an unchanged value adds no history step and no project write; resetting restores every documented default in one history step while colour mode, tint, custom colour and the existing grass bindings keep their values.
- **SC-005** Save and reopen a project with edited values in all controls: every value and the rendered appearance are restored. A duplicated definition carries the same values and edits independently; a registered scenario shows the definition's contrast values, as it does colour mode and tint.
- **SC-006** After editing contrast on a visible meadow, blade positions, blade count, selection and resident grass data are identical to before, and the edited appearance is visible by the next displayed frame with no measurable regeneration pause; the existing grass performance target is retained.
- **SC-007** Feeding a project file with an out-of-range or non-numeric value for any contrast setting, or a newer-format file missing one, is refused with a message naming the definition and the setting, and the previously accepted scene and its history stay usable.

## Assumptions

- The controls belong to the shared shader definition in the Shaders panel (the existing Grass section), matching how grass colour mode, tint and custom colour are authored. Per-zone or per-placement overrides are out of scope, and so is agent (MCP) access — no MCP tool edits shared shader definitions today.
- Values are single authored constants. Varying contrast across a surface through the paint channels is out of scope for this feature, though the existing painted-setting machinery may be reused later.
- This supersedes [directional grass lighting](../130-improve-grass-lighting/spec.md)'s decision that the lighting parameters are runtime-only, not authored and not shown in the editor, for the contrast and lighting-shaping settings covered here.
- The defaults are the values currently baked into the grass shader: clump brightness 1.00 (the average multiplier; with the 0.24 contrast the clump range is 0.88..1.12), clump contrast 0.24, contrasting-patch scale 0.18, colour-to-shape grouping 0.6; sparse root shade 0.78, dense root shade 0.40, tip lighten 1.18, transmission 0.55, backlight colour (1.00, 0.85, 0.60), minimum direct light 0.15, band thresholds 0.58 and 0.78, band softness 0.06; curvature lean 0.45, clump lean 0.45, leaf gain 1.60, per-blade lean 0.10, slope bias 3.00.
- The lighting-shaping controls from feature 130 (curvature lean, clump lean, leaf gain, per-blade lean and slope bias) are included in this group. Blade geometry, the distance blend and the colour-space constants remain fixed.
- The ranges are chosen so any allowed combination is usable: the defaults sit comfortably inside them and the ordering rules keep the root/tip and band relationships valid.
- Saving these settings advances the project file format; older builds refuse the newer file, as they already do for format increments. A file from an earlier format loads with the documented defaults, and its next save writes the newer format.
- The existing performance target and the existing grass features (wind, painted density/height/width/curvature/variation/response, distance blending, quality levels) are unchanged.
