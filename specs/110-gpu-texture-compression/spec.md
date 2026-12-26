# Feature Specification: BC7 and BC5 GPU texture compression

**Feature Branch**: `main` (feature directory `110-gpu-texture-compression`)

**Created**: 2026-12-25

**Status**: Draft

**Input**: User description: "Introduce GPU compression using BC7 and BC5."

## Clarifications

### Session 2026-12-26

- Q: When deciding whether two material uses can share a single resident compressed texture, what should define "the same texture"? (FR-007) → A: Same source path (current content revision) plus the same material interpretation/format.
- Q: Where should reviewers and tests read the per-texture report (role, dimensions, selected format, resident bytes, bypass reasons) and the startup capability failure message? (FR-005, FR-004) → A: Editor inspector plus machine-readable dump/log file; startup failures print to stderr and exit non-zero.
- Q: Should display colour, colour-with-alpha and emissive textures be interpreted in sRGB colour space while numeric material textures (packed metallic/roughness, normals) remain linear, as an explicit behavioural requirement? (FR-002) → A: Yes; display roles use sRGB, numeric roles use linear, and a source used in both roles yields distinct resident textures.
- Q: For images whose width or height is not a multiple of four (e.g. 1×1, 3×7, 1025×513), how should the partial edge blocks be filled before compression? (FR-006, Edge Cases) → A: Replicate the last valid pixel into padded texels (clamp-to-edge).

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Keep more locations ready to visit (Priority: P1)

As a player moving between school locations, I want recently visited rooms to remain available within the existing memory budget. The original classroom alone used about 1,080 MiB for textures before the city was added.

**Why this priority**: This is the largest measured cost of the classroom. Reducing it allows more rooms to stay loaded without lowering the resolution of their artwork.

**Independent Test**: Compare the compressed classroom with city scenery against measurements from the same asset revision before compression. Visit three independently textured copies and revisit the first under the existing 2 GiB environment budget on a device with sufficient free memory.

**Acceptance Scenarios**:

1. **Given** both formats are supported, **When** the classroom loads, **Then** its colour and illuminated surfaces use BC7 and eligible surface normals use BC5, with original dimensions and full distance detail.
2. **Given** the three rooms fit together, **When** the player revisits the first, **Then** it remains resident and requires no repeat texture upload.
3. **Given** shared textures and enough additional rooms to exceed the budget, **When** unused rooms are evicted, **Then** shared textures remain valid for other users and their memory is released and deducted once on final release.

---

### User Story 2 - Preserve artwork during editing and play (Priority: P2)

As an artist I want to keep editing ordinary source images and see consistent colours, silhouettes and lighting on characters, props and scenery.

**Why this priority**: Savings are useful only if artists can trust the result without maintaining duplicate assets.

**Independent Test**: Compare fixed views of a character, a prop and the classroom against uncompressed references. Change a texture in place and perform the usual asset reload.

**Acceptance Scenarios**:

1. **Given** fine hair, eyelashes and painted clothing, **When** the actor moves from close-up to full-body view, **Then** cutouts remain clear and skin and clothing retain their colour.
2. **Given** a textured prop and classroom desk, **When** lighting direction changes, **Then** highlights and surface relief follow the reference. The desktop stays opaque and the skyline remains visible through the windows.
3. **Given** one source used for different material purposes, **When** its contents change at the same path, **Then** each use reflects the edit on reload with its own correct interpretation. The artist need not rename or manually recompress it.

---

### User Story 3 - Check minimum desktop GPU support at startup (Priority: P1)

As a player or editor user, I want to know immediately if my selected graphics device lacks either required texture format.

**Why this priority**: Both BC7 and BC5 are minimum requirements for desktop rendering. A clear startup error prevents a failure partway through loading a project.

**Independent Test**: Start the editor and game with both formats, BC7 alone, BC5 alone and neither format. Check the outcome before scene assets load.

**Acceptance Scenarios**:

1. **Given** the selected device supports sampling both BC7 and BC5, **When** the editor or game starts, **Then** the capability check passes and normal loading proceeds.
2. **Given** either or both formats are unavailable, **When** the editor or game starts, **Then** startup stops before scene loading with a message naming the selected device and each missing format. No compatibility mode is offered.
3. **Given** damaged source data or a failed conversion, **When** loading fails, **Then** the error identifies the asset and reason, no partial load remains charged and a corrected asset can be retried.

### Edge Cases

- Tiny images, narrow strips, odd dimensions and the smallest distance levels must preserve edge pixels without stretching, wrapping or dropping levels; partial edge blocks are padded by clamping the last valid pixel.
- A single image may serve both colour and surface detail. Reuse is safe only when both interpretations agree.
- A normal map may carry independent information in additional channels. Preserve that information even when two-channel compression would lose it.
- Replacing an image with one of the same name and dimensions must invalidate stale results. Interrupted preparation must never expose incomplete data.
- Cancellation during a location change must preserve resources still used by other locations.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Sugoi MUST automatically apply compression to eligible environment, prop and actor material textures in editor and gameplay, preserving source files, asset references, dimensions and the full set of smaller images used at distance (mip levels).
- **FR-002**: Sugoi MUST keep eligible colour, colour-with-alpha, emissive and packed metallic/roughness textures resident in BC7. Preserve the distinction between display colours (colour, colour-with-alpha and emissive interpreted as sRGB) and numeric material values (packed metallic/roughness interpreted as linear), including opacity thresholds. A source used in both a display and a numeric role MUST yield distinct resident textures.
- **FR-003**: Sugoi MUST use BC5 for tangent-space normals whose direction can be recovered from two components, interpreted as linear. Preserve direction, strength and orientation under lighting. Keep maps requiring independent extra channels or signed depth uncompressed. Material use determines interpretation even when filenames are misleading.
- **FR-004**: Desktop editor and game startup MUST require hardware sampling support for both BC7 and BC5 on the selected graphics device. If either is missing, Sugoi MUST stop before loading scene assets, identify the device, both requirements and every missing format, write the failure to stderr and exit with a non-zero status. Sugoi MUST NOT fall back to partial compression, software emulation or uncompressed rendering for unsupported hardware.
- **FR-005**: Sugoi MUST report each texture's role, dimensions, selected format, resident bytes and any reason for bypassing compression, exposed both in an editor-inspectable list and in a machine-readable dump/log file. Reviewers may use pre-feature measurements and images for comparison without requiring an uncompressed runtime mode.
- **FR-006**: Memory reporting MUST include every mip level and complete storage blocks at edges padded by clamp-to-edge replication, count each distinct resident representation once and retain the existing geometry charges and environment eviction policy. Do not keep a redundant uncompressed GPU copy after successful compression.
- **FR-007**: Compatible uses MUST share a resident texture, where compatibility is the same source path (at its current content revision) and the same material interpretation/format. Incompatible interpretations of the same source MUST remain distinct. Final release, cancelled loads and failed loads MUST return the corresponding memory and preserve other users' resources.
- **FR-008**: Existing reload and restart workflows MUST reflect changes to source content or material role. Unchanged textures MUST NOT be recompressed during ordinary frame rendering or on a resident revisit.
- **FR-009**: Missing or invalid required sources and unexpected compression failures MUST produce actionable diagnostics and permit retry after correction. Silent substitution of stale or blank images is prohibited.
- **FR-010**: On supported hardware, in-scope textures MUST remain uncompressed only when the required channels cannot be preserved or compression would provide no memory saving across the complete mip chain. These content exceptions never waive FR-004.

### Key Entities

- **Source texture** — the artist's image, its current contents, dimensions and intended material use.
- **Resident texture** — one shared GPU representation keyed by source path, content revision and material interpretation/format, with mip levels, byte cost and current users.
- **Memory comparison** — a record of the same asset set under matching viewing conditions before and after the feature.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: On a device supporting both formats, the classroom including the city uses at least 70% fewer resident texture bytes than the same uncompressed revision. All source dimensions and mip counts remain unchanged. Compare unique texture payloads after loading settles, excluding geometry, temporary transfers and driver overhead.
- **SC-002**: Three classroom-sized environments with independent textures remain resident together within the existing 2 GiB budget on a sufficiently provisioned machine. Returning to the first causes zero texture uploads. After ten cycles of loading, forced eviction and release, accounted memory returns to its starting value with no leaked references.
- **SC-003**: Matched near and far views pass all visual checks in Story 2. Across the reference hair and eyelash masks the visible pixel count changes by at most 1% per view. For a reference normal map, at least 95% of decoded directions differ from the corresponding uncompressed directions by at most five degrees.
- **SC-004**: For each desktop target, all eight startup cases (editor and game across four support combinations) produce the expected result. Both full-support cases load the scene. All six unsupported cases stop before scene loading and correctly identify every missing format. On supported devices, each texture uses the expected format or documented content exception. Reported texture bytes match an independent calculation for every level, including 1×1, 3×7 and 1025×513 samples.
- **SC-005**: A same-size source edit, role change and restart each show the expected current artwork without manual conversion. Cancellation, corrupt input and failed compression each leave no partial charges, and all corrected loads succeed.

## Assumptions

- The minimum applies to graphical desktop builds on Windows, Linux and macOS. Headless workflows that never initialise graphics remain independent of GPU availability. Mobile support and compatibility with older GPUs are out of scope.
- The editor and game modes share the single desktop startup path, so the startup capability check covers both modes with the same result.
- The existing actor and static material workflows define the supported inputs. UI, fonts, portraits, render targets, geometry compression, lower-resolution substitutes and changes to the environment budget are outside this feature.
- Artists retain their editable originals. The preparation method, storage of derived data and choice of encoder are planning decisions. No Blender exporter changes are required.
- The classroom with city scenery, a cutout-heavy actor and a normal-mapped prop are available for local visual review. Small redistributable fixtures can exercise edge cases and simulated device capabilities independently of those assets.
- The savings target applies to resident texture payloads on capable devices. Total video memory also depends on other assets, rendering resources and driver allocations.

