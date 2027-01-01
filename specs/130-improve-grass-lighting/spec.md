# Feature Specification: Directional grass lighting

**Feature Branch**: `main` (feature directory `130-improve-grass-lighting`)
**Created**: 2027-01-01
**Status**: Draft
**Input**: Make sunlight visibly change the appearance of painted grass as the sun rotates. Give the field depth, warm backlit tips and moving highlights that follow the wind.

## Clarifications

### Session 2027-01-01

- Q: At what scale should directional lighting variation be most apparent? → A: Broad clumps dominate, with subtle lighting variation between individual blades.
- Q: How should grass lighting respond to camera movement with a stationary sun? → A: Sunlight and shade stay anchored to the landscape. Warm transmission changes with viewing direction.
- Q: How should cel lighting change as blades move between light and shade? → A: Keep distinct brightness bands with softened transitions that prevent flicker during motion.
- Q: Should grass density affect root shading? → A: Dense grass has darker roots than sparse grass. Height does not independently control this shading.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Direct the light across a flat lawn (Priority: P1)

As a scene author, I want to turn the zone sun and see which clumps catch the light, even from a camera looking down at the lawn.

**Why this priority** — The current lawn looks almost unchanged as the sun rotates. This makes it difficult to compose a scene around light direction.

**Independent Test** — Use a flat, evenly painted lawn with a uniform mid-green colour, varied blade lean, zero wind strength, white sun at 45° elevation and ambient 0.15. Lock a close camera looking down 60° from horizontal. Rotate only the sun's horizontal direction (yaw) through a full turn.

**Acceptance Scenarios**

1. **Given** the fixed view, **when** the sun turns through 180°, **then** some groups of blades brighten while others darken. A uniform change in lawn brightness fails this test.
2. **Given** a complete turn, **when** the sun returns to its starting direction, **then** the original highlight pattern returns and blade positions remain fixed throughout.
3. **Given** the same lawn, **when** the author changes sun elevation, colour or ambient light separately, **then** each edit affects the grass immediately and undo restores the previous appearance.

### User Story 2 - See depth and sunlight through the tips (Priority: P2)

As an artist, I want shaded roots and luminous tips so a dense field reads as layers of leaves in sunlight.

**Why this priority** — Depth and warm highlights give the grass its stylised appearance in close and grazing views.

**Independent Test** — View a still, dense green meadow just above blade height. Place a low white sun ahead of the camera, then move it behind the camera at the same elevation.

**Acceptance Scenarios**

1. **Given** a view towards the low sun, **when** sunlight shines through the grass, **then** exposed tips show a warmer, brighter glow than in the reverse lighting setup. Individual blades remain distinguishable.
2. **Given** either lighting setup, **when** inspecting a clump from base to tip, **then** the sheltered bases stay darker than the exposed upper blades and the ground retains its own shading.
3. **Given** ambient light alone, **when** the sun direction changes, **then** the grass retains its shaded bases without directional highlights or glow.
4. **Given** still grass and a fixed low sun, **when** the camera orbits the same clumps, **then** the same clumps retain their underlying light and shade while the warm tip glow strengthens towards the sun and fades looking away.
5. **Given** adjacent sparse and dense strips of equal-height grass under the same light, **when** the author paints a gradual change in density between them, **then** visible blade bases darken progressively towards the dense strip and the ground remains unchanged.

### User Story 3 - Follow gusts across the meadow (Priority: P3)

As a player, I want to see travelling patches of light and shade as the wind bends grass in sunlight.

**Why this priority** — Moving highlights make the existing wind readable across a field.

**Independent Test** — With a fixed camera and side lighting, watch a gust cross two adjacent painted surfaces alongside a strip with zero wind response.

**Acceptance Scenarios**

1. **Given** a travelling gust, **when** neighbouring blades bend and recover, **then** highlights follow the bend across the boundary without a visible seam or isolated flashing blades. In cel grass, distinct bands of brightness remain visible as clumps ease between them.
2. **Given** steady sunlight, **when** the responsive grass moves, **then** the sheltered test strip stays visually still. Setting zone wind strength to zero stops all moving grass highlights.

### Edge Cases

- With the sun directly overhead, rotating yaw alone has no visible effect. Near overhead, highlights remain stable as the sun passes the highest point.
- On slopes, the overall sunny and shaded sides remain readable beneath local variation. Straight, identical blades may respond alike.
- At sparse painted edges, darkening stays on blades. Bare paths and areas with grass disabled remain unchanged.
- As grass recedes into the ground colour, highlights fade without a bright ring, abrupt band or distracting sparkle.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** Visible grass MUST respond to zone sun direction, colour and ambient edits by the next displayed frame, including undo and redo. Changing light alone MUST preserve blade shapes, placement, coverage and authored colours.
- **FR-002** Under oblique sunlight, blade lean and curvature MUST influence brightness even in downward views. Broad patches of light and shade across similarly leaning neighbours MUST dominate the local lighting pattern. Differences between individual blades within each clump MUST remain subtle. The overall lighting of the slope MUST remain readable.
- **FR-003** Grass MUST show sheltered, darker bases and lighter exposed tips. Looking towards a low sun MUST produce warm transmitted light strongest towards the tips, diminishing as the view turns away from the sun. With wind and sun fixed, camera movement MUST preserve the underlying pattern of sunlight and shade on the landscape. Only transmitted light may vary with viewing direction.
- **FR-004** Direct highlights and transmission MUST follow the sun's colour and disappear when its contribution is zero. Ambient lighting MUST retain visible root-to-tip depth on the test lawn.
- **FR-005** Moving highlights MUST follow the existing wind and painted response, remain continuous across adjoining equally exposed patches and stop where bending stops.
- **FR-006** Both PBR and cel grass MUST exhibit these responses in the editor and playback while retaining their respective smooth and banded shading styles. Cel grass MUST soften the transitions between distinct brightness bands so moving blades cross them without abrupt flashes. Surface, tinted surface and custom colour MUST retain their existing sources.
- **FR-007** Existing projects MUST gain the lighting change without repainting, additional assets or settings changes. Grass lighting MUST leave other surfaces unchanged and remain stable across viewing distances and existing quality levels.
- **FR-008** Root shading MUST increase progressively with local authored density, including painted density. Sparse grass MUST retain lighter shading at its roots than dense grass while keeping its bases darker than its tips. Blade height, camera distance and quality settings MUST NOT independently change the strength of this darkening on full-detail blades.

### Key Entities

- **Zone light** — The existing sun direction, light colour and ambient level shared by the scene.
- **Painted grass** — Existing blades whose shape, colour, lighting style and response to wind determine their appearance.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** For each lighting style, capture Story 1 at 0°, 90°, 180°, 270° and 360°. In at least one opposite pair, reviewers can mark two distinct multi-blade patches whose relative brightness reverses. At normal viewing size the clumps stand out first. Close inspection shows smaller brightness differences between individual blades at comparable heights within each clump. The first and last views match. Repeat in playback with the same result.
- **SC-002** In both styles, raising the sun from 10° to 80° brightens the still lawn overall, a red sun visibly reddens lit blades, and increased ambient light lifts shaded bases. Each edit and undo is visible within one displayed frame.
- **SC-003** In both styles, side-by-side Story 2 views show warmer, brighter tips towards the sun and darker bases in both directions. With wind off and the low sun fixed, track two identifiable clumps through a half orbit at constant distance and height. The warm tip glow fades from the sun-facing view to the reverse view while the main light and shade stay on the same clumps. With the sun contribution at zero, all four quarter-turn views match.
- **SC-004** During a 10-second Story 3 observation with at least one crossing gust, reviewers can track a highlight across the join with no visible break, flashing or motion on the zero-response strip. Run in both styles. In cel grass, verify that distinct brightness bands remain visible during a gust and transitions between them show no flicker. Repeat with wind off and observe no moving highlights.
- **SC-005** Open an existing meadow unchanged. Compare all six lighting-style and colour-source combinations at matched camera and wind time in editor and playback. All agree on highlight placement and colour source. Walk from close to distant grass at each enabled quality level with no new visible seams or bands. With grass off, the ground matches the pre-change scene.
- **SC-006** Retain feature 129's performance target on the same development machine and camera route. At 1920 × 1080 on High, at least 95% of frames finish within 1/60 second during a 60-second traversal of a 100 × 100 m meadow at 400 nominal blades/m².
- **SC-007** In both styles, compare visible blade bases at three equally lit points along a painted density gradient (25%, 50% and 100% of the same nominal density). With wind off and a uniform colour, bases become progressively darker at each point. Repeat with a different uniform blade height and verify the same ordering and unchanged root shading at each density. The bare end of the gradient shows unchanged ground.

## Assumptions

- This refines [procedural grass](../129-procedural-grass/spec.md), particularly FR-007. Existing zone lighting, wind, painting and quality controls supply all inputs.
- The visual goal is stylised, coherent sunlight with readable blade detail. The reference images guide the appearance. Exact palette matching and new artistic controls are outside scope.
- Sheltered roots are a visual effect. Individual cast shadows, new scene shadow systems, character interaction and changes to grass geometry or wind motion are outside scope.
