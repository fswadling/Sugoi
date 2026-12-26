# Feature Specification: Panoramic skydomes

**Feature Branch**: `main` (feature directory `112-panoramic-skydomes`)

**Created**: 2026-12-26

**Status**: Draft

**Input**: Allow a zone to display a full 360° equirectangular panorama using its existing skydome. Give authors texture, rotation and brightness controls. Retain disabled and procedural skies. Exclude cylindrical projection.

## Clarifications

### Session 2026-12-26

- Q: When an author chooses a panorama in the inspector, which image files should the picker offer? → A: A dedicated `assets/skies/` folder is scanned for image files; the picker offers those images, and the zone saves the chosen image's path relative to the project's `assets/` root (e.g. `skies/classroom.png`).
- Q: What range of brightness values should an author be allowed to commit? → A: Bounded 0 to 2, allowing dimming to black and brightening up to double.
- Q: Should this feature create a classroom acceptance fixture, or is that fixture assumed to exist outside the feature? → A: A suitable fixture is assumed to be provided separately; this feature only defines the visual acceptance procedure.
- Q: Should the 2:1 aspect-ratio check be exact, or should it allow a tolerance for near-2:1 images? → A: Exact — the image width must equal exactly twice its height.
- Q: Where should the author see the diagnostic when a zone's active panorama reference is missing or unreadable? → A: Only in the existing on-screen diagnostics list/report and console log.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - See a distant skyline from anywhere in a zone (Priority: P1)

As a scene author, I want to pick one panoramic image for the distant view so I can stage a city outside classroom windows without modelling a surrounding shell.

**Why this priority**: A distant background should stay aligned with the world while nearby trees, roofs and window frames move naturally across the view.

**Independent Test**: Use a seamless panorama with labelled compass points in an empty zone, then in a room with unobstructed windows and foreground objects. Walk, rotate and look straight up and down in the editor and in play.

**Acceptance Scenarios**:

1. **Given** a valid panorama, **When** the author selects it in the zone inspector, **Then** the zone shows the entire image around the viewer with an upright horizon, high-contrast labels legible at a 1920 × 1080 view and no extra sun.
2. **Given** a fixed viewing direction, **When** the player walks between windows, **Then** distant landmarks retain their direction while near objects move across them and opaque surfaces hide the sky.
3. **Given** a seamless source, **When** the viewer completes a full turn and looks at both poles, **Then** no gap, duplicated strip, inverted sky or exposed clear colour appears. Selecting scenery and moving through the zone work as before.

---

### User Story 2 - Compose the view in the inspector (Priority: P2)

As an artist, I want to frame a landmark in a particular window and adjust sky brightness independently of the scene lighting.

**Why this priority**: A single image can serve multiple locations without editing the artwork.

**Independent Test**: Assign one panorama to two zones. Rotate and dim one, undo and redo the edits, then switch between all three sky modes.

**Acceptance Scenarios**:

1. **Given** a centred landmark, **When** the author rotates the sky by 90°, **Then** the landmark moves one quarter turn horizontally without tilting the horizon. A full turn restores the starting alignment.
2. **Given** a panorama at normal brightness, **When** the author dims it, **Then** only the sky darkens. Changes to zone lighting leave the panorama unchanged.
3. **Given** a drag through several values, **When** the author releases the control and undoes once, **Then** the entire drag is reversed. Redo restores the final value in the edited zone alone.
4. **Given** an authored procedural sky, **When** the author switches to a panorama, disables the sky and returns to each enabled mode, **Then** both modes retain their last settings and disabled mode draws no sky.

---

### User Story 3 - Reopen and share authored skies (Priority: P1)

As a scenario author, I want the correct sky to return when I revisit a zone, reload a project or load a saved scenario, including zones with no environment.

**Why this priority**: Existing projects must retain their appearance, and scene authors must be able to rely on a saved composition.

**Independent Test**: Round-trip a project with two zones sharing a panorama and different settings, an empty zone and a legacy scenario. Repeat with an unavailable image.

**Acceptance Scenarios**:

1. **Given** two zones referencing the same image, **When** the project and registered scenario are reopened, **Then** each zone restores its own sky. Switching zones leaves no previous sky visible.
2. **Given** existing disabled and procedural zones, **When** they load and are saved again, **Then** their original colours, enabled state and procedural sun behaviour are preserved.
3. **Given** an active panorama reference whose source is missing or unreadable, **When** the zone opens, **Then** the author sees a diagnostic naming the zone and image in the existing diagnostics list, can replace the reference and can save the repaired project.

### Edge Cases

- A conventional 3:1 skyline strip, and any other deviation from the exact 2:1 ratio, fails the check. Rejecting an image during selection preserves the previous valid sky and undo history.
- Opposite image edges meet at the longitude boundary. A source with mismatched edges may show its own seam. Automatic image repair is outside scope.
- Negative rotations and rotations beyond a full turn wrap consistently. Invalid numeric edits leave the previous value intact.
- A missing image retained in an inactive mode must not prevent disabled or procedural rendering.
- Two zones can share a source while using different orientations. Releasing one must not invalidate the other.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Each zone MUST support exactly three sky modes, Disabled, Procedural and Panoramic. New zones default to Disabled. Existing settings without a mode map enabled skies to Procedural and disabled skies to Disabled, retaining authored colours.
- **FR-002**: The inspector MUST offer a panorama picker listing the project's `assets/skies/` image files, horizontal rotation and brightness for Panoramic mode. Procedural mode retains its existing colour controls and light-directed sun. Mode changes preserve inactive settings.
- **FR-003**: A panorama MUST be a readable image whose width is exactly twice its height (2:1), representing 360° of longitude and 180° of latitude. The picker MUST reject incompatible or unreadable images with the reason and expected format. Entering Panoramic mode without an image requires a valid selection before committing. Cancelling leaves the zone unchanged.
- **FR-004**: The sky MUST follow camera rotation while remaining independent of camera position, including in environment-less zones. At zero rotation the image centre faces the default horizontal forward direction. Image right follows a rightward turn, the top faces up and the midpoint lies on the horizon. Wrap horizontally and keep the poles distinct.
- **FR-005**: The panorama MUST remain behind all scene geometry and introduce no selectable object, collider or change to environment bounds. It MUST contribute no lighting, shadows, reflections or additional procedural sun.
- **FR-006**: Rotation MUST default to 0° and wrap every 360°. Positive angles move landmarks clockwise viewed from above. Brightness MUST default to 1, accept values from 0 to 2 inclusive and scale sky intensity in linear light before display conversion. Zero produces black. Invalid edits outside that range MUST be rejected.
- **FR-007**: Edits MUST preview live and each committed edit MUST be one reversible step on the existing undo history, scoped to the edited zone. Editor and gameplay MUST agree at matching camera and sky settings.
- **FR-008**: Project saves and scenario staging MUST preserve mode, assets-root-relative image reference, rotation, brightness and procedural colours for each zone. The active zone alone determines the visible sky.
- **FR-009**: A broken active reference MUST produce the disabled sky appearance, retain the reference for repair, and report a diagnostic naming the zone, source and reason through the project's existing diagnostics list and console log. Never silently display a different image. Replacing it with a valid selection MUST restore the sky.
- **FR-010**: Eligible panoramas MUST follow Sugoi's BC7 display-colour, mip level, memory reporting and cache cleanup rules from features 110 and 111. Compatible simultaneous uses MUST share one resident image. Rotation and brightness edits MUST cause no new image compression or upload. A changed source MUST be current on the next project load.
- **FR-011**: Defaults, legacy interpretation, validation, undo and redo, zone isolation and persistence MUST be verifiable without a graphics device. Visual acceptance MUST include a rendered panorama, foreground occlusion and a full camera turn.

### Key Entities

- **Zone sky** — the mode and saved settings belonging to one zone, including the settings captured by a scenario.
- **Panorama** — a reusable project image containing a full spherical view. Its identity is independent of any zone's rotation or brightness.
- **Sky composition** — the orientation and apparent intensity chosen for a particular zone.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: An author can assign a project panorama, centre a landmark in a chosen window and adjust brightness entirely in the inspector with zero environment mesh edits.
- **SC-002**: In a fixed 1920 × 1080 view, a visible reference landmark shifts by at most one pixel after a 10 metre camera translation at fixed orientation or a full 360° rotation. A 90° rightward camera turn recovers the centre landmark after a positive 90° sky rotation. All six labelled viewing directions appear correctly.
- **SC-003**: At brightness 0, 0.5 and 1, a midtone sky patch measures black, half and full reference linear intensity within 2% of full reference intensity. Opaque foreground reference pixels remain unchanged under fixed lighting.
- **SC-004**: All three modes round-trip through project and scenario saves with and without an environment. Legacy fixtures retain their original appearance. Each committed control edit passes a single undo and redo cycle.
- **SC-005**: A 4096 × 2048 reference sky with full distance levels occupies at most 11 MiB of resident texture payload across two simultaneous compatible uses. Ten rotation and brightness edits add zero texture uploads.
- **SC-006**: A missing image, corrupt image and incorrect aspect ratio each produce a specific diagnostic. In every case the author can restore a valid panorama without recreating the zone.

## Assumptions

- Feature 092 supplies the existing zone sky and editor workflow. Features 110 and 111 govern texture compression and stale cache cleanup.
- 4096 × 2048 is the recommended authoring size. Other 2:1 sizes within existing project texture limits are valid. Artists supply seamless, opaque, standard dynamic range colour artwork. Any source alpha is ignored.
- Panorama images live in the project's `assets/skies/` folder and are referenced by a path relative to the project's `assets/` root (e.g. `skies/classroom.png`). The picker scans that folder only.
- The existing classroom's 3:1 artwork requires a separate content replacement. This feature leaves existing environment assets untouched and does not create an acceptance fixture; a suitable classroom fixture exposing the sky through its windows without a surrounding backdrop mesh is assumed to be provided separately.
- Cylindrical projection, cubemaps, automatic panorama conversion, weather, sky transitions, image-based lighting and monitoring external file changes during play are outside scope.
