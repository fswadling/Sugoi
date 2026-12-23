# Feature Specification: Larger Morph Libraries

**Feature Branch**: `main` (feature directory `107-larger-morph-libraries`)

**Created**: 2026-12-23

**Status**: Draft

**Input**: Part 2 of “Animated shape keys for Sugoi” — make full facial libraries available alongside animated garment corrections.

## Clarifications

### Session 2026-12-23

- Q: How should Sugoi handle shape keys with no effect on positions or normals? → A: Automatically exclude empty manual keys and report their names. Keep existing validation for required animated corrections.
- Q: Which shape keys should be selected by default? → A: Select all usable manual keys by default. Artists can exclude individual manual keys. Required corrections remain mandatory.
- Q: How should artists find controls in the Inspector? → A: Search by name and filter by manual, automatic and currently active controls.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Keep the full expression library (Priority: P1)

A character artist exports Akane with every usable facial expression and her linked seated correction. The artist can see what fits before publishing and can inspect the same names after loading.

**Why this priority** — The eight-control ceiling forces artists to discard expressions to make room for clothing.

**Independent Test** — Export 57 distinct facial controls and one linked correction, then open the character in the Inspector.

**Acceptance Scenarios**:

1. **Given** that selection, **when** the artist converts and loads it, **then** all 58 controls appear once, including one read-only correction covering every linked piece.
2. **Given** 128 usable manual keys selected by default and one required correction, **when** conversion is attempted, **then** it reports 129 requested, one required and 127 manual places available, preserving the prior export. Excluding one manual key allows conversion with 127 manual controls and the required correction.
3. **Given** an existing valid eight-control character, **when** loaded unchanged, **then** its names, cues and appearance remain usable.
4. **Given** manual and automatic controls whose distinct names contain the same search term, **when** the artist selects Automatic and Active, **then** only matching read-only corrections with positive effective weights appear. As the last match reaches zero the Inspector shows no matches. Clearing search and filters restores the complete list without changing weights.

### User Story 2 - Combine expressions during animation (Priority: P1)

A director layers expressions while the actor sits. Another instance of the character plays a different performance.

**Why this priority** — A larger selection only helps if every selected control can contribute at once.

**Independent Test** — Play a character with 127 manual controls and one correction at nonzero weights alongside a neutral copy.

**Acceptance Scenarios**:

1. **Given** overlapping influences including the last control, **when** preview and gameplay display the pose, **then** the surface and outline reflect every contribution and the neutral copy remains unchanged.
2. **Given** a manual expression returned to zero, **when** another name is requested, **then** no obsolete assignment prevents it from taking effect.
3. **Given** a running correction, **when** a cue attempts to crossfade into it, **then** the cue reports the ownership error and neither weight changes.

### User Story 3 - Assess the cost of a larger cast (Priority: P2)

A scene author compares the same scene with the previous library, a full face library and a capacity stress case before choosing a production configuration.

**Why this priority** — Authors need measured costs for both idle characters and expressive close-ups.

**Independent Test** — Repeat a fixed camera sequence with one and multiple instances, recording graphics memory and frame times.

**Acceptance Scenarios**:

1. **Given** repeated instances of one asset, **when** another is added, **then** its weights are independent and the shared deformation data is stored only once.
2. **Given** a loaded library with all weights zero, **when** the actor plays, **then** it matches the undeformed pose and skips reading deformation entries.

### Edge Cases

- No library, an empty library and an all-zero performance must each remain valid.
- If required controls alone exceed capacity, identify them and fail even with no manual selection.
- Edge-case coverage of normal-only changes, overlapping controls and the same-control duplicate rule follows FR-002, FR-003 and FR-007.
- A structurally incompatible companion, a v2 identity mismatch or an invalid range must fail visibly for that asset without disturbing other actors.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** — Supersede the eight-control limits of spec 037 FR-006 and spec 106 FR-008 across Blender export, selection, conversion, loading, editing and playback. Each asset MUST support 0 through 128 logical controls inclusive, all usable concurrently.
- **FR-002** — Count verified linked groups once under spec 106, with each verified automatic linked group forming exactly one logical control. Reserve every required automatic control first. For manual-only and animated sources, including legacy v1 files, conversion automatically excludes manual keys whose position and normal changes are all exactly zero across all targets before counting capacity. Report each excluded name. Keep normal-only keys and any nonzero float32 change, including subnormal values, and retain spec 106 validation for required corrections. Default to all usable manual keys. Allow artists to exclude individual manual keys, including all of them, while keeping required corrections mandatory. The Blender exporter reports the required count and a manual allowance of 128 minus that required count before manual-key eligibility; the converter reports required, selected and remaining counts after excluding empty manual keys. Identify over-capacity selections without silently pruning or reclassifying controls.
- **FR-003** — Conversion MUST reject more than 128 usable controls after exact-empty exclusion, and loading MUST independently reject more than 128 declared controls before filtering or GPU access; both stages MUST reject duplicate contributions, invalid ranges and structurally incompatible companions. Both stages MUST verify required v2 model and morph data identities and reject missing or mismatched identities. Legacy v1 validation covers structure and ranges only. A structurally valid same-size substitution cannot reliably be identified in v1. Report the asset and cause, including companion path and affected control or group where applicable. Failed conversion MUST preserve the last valid output.
- **FR-004** — Existing valid legacy and animated assets MUST remain playable and usable unchanged; conversion may omit only exact-empty manual keys reported under FR-002. The Inspector MUST expose every control by name, keep automatic weights read-only and allow manual cues to address every manual name regardless of order. The Inspector MUST combine case-insensitive substring search by control name with an ownership filter (All, Manual or Automatic) and an independent Active filter. Active means the selected instance’s current effective weight is greater than zero. Results MUST update during playback. Filtering MUST affect only visibility.
- **FR-005** — Each instance MUST maintain independent weights clamped to [0,1]. Zero manual weights MUST never block another name. Preserve spec 106 timing, blending, cue ownership and reset behaviour at full capacity.
- **FR-006** — Apply all weighted position and normal changes before skeletal posing, including smooth outline normals. Surface and outline MUST agree in preview and gameplay.
- **FR-007** — Shared deformation storage MUST scale with vertex count plus affected vertex/control pairs. Omit exact zero changes, retain normal-only changes and avoid a temporary full vertex-by-control table. Upload shared data once per loaded asset. Size reusable actor state to its library and avoid per-frame morph allocations after warm-up.
- **FR-008** — Actors without active weights MUST skip deformation reads. Support assets without morphs and retain the existing number of graphics resource bindings.
- **FR-009** — Document selection, capacity errors, conversion, inspection and playback. Produce matched trial exports for the six cast members and record expression coverage, omissions with reasons, graphics memory and frame-time comparisons.

### Key Entities *(include if feature involves data)*

- **Logical control** — A named manual expression or automatic correction with one weight, possibly affecting several mesh pieces.
- **Morph library** — The complete set of controls and their shared changes for one character asset.
- **Performance** — One actor instance’s current manual and animation-driven weights.
- **Terminology** — A source manual key (also called a manual expression or manual name) is one manual control; an automatic correction is one automatic control; a non-Basis face key is a source shape key.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** — Valid libraries of 0, 1, 8, 9, 57 and 128 controls pass conversion, loading and playback. Blender accepts 8, 9 and 128 independent required groups, reports 120, 119 and 0 remaining manual places respectively before manual-key eligibility, and rejects 129 required groups by name before publication. Excess optional candidates remain available for selection. Conversion rejects 129 usable selected controls without truncation; independent loading rejects 129 declared controls before any filtering without truncation. Legacy fixtures remain playable.
- **SC-002** — Trial exports from artist-prepared sources account for every non-Basis face key on Akane, Rei, Mari, Natsuki, Ren and Shiraishi; a missing source leaves this criterion open. In a manual-only trial, selecting 128 usable manual keys (including a normal-only key) plus one explicitly selected empty manual key (129 selected) produces 128 controls and names the omitted key in the report. In a mixed trial, selecting 127 usable manual keys (including a normal-only key), one empty manual key and one required group (129 selected) yields 128 controls with the same omission report. Exact-empty testing includes the smallest positive normal float32 value (approximately 1.175e-38) and the smallest positive subnormal (approximately 1.4e-45), which remain non-empty. All usable independent expressions and required corrections fit without any omission due to the former limit.
- **SC-003** — In a 128-control overlap test, weights and posed vertex changes agree with independently calculated values within 0.0001 in both passes (cel and outline draws). A second instance shows no unintended change. Switching to an identical skeletal pose with a zero correction track and clearing manual weights restores the unmodified pose without overriding automatic controls.
- **SC-004** — Warm playback over 1,000 frames incurs zero recurring morph allocations. Adding a second instance duplicates zero bytes of shared deformation data. The original eight-control Akane fixture’s packed morph data is smaller than its 5,121,280-byte dense baseline, and its measured graphics allocation for morph data is lower.
- **SC-005** — Publish a reproducible comparison on named hardware with identical settings, both passes (cel and outline) enabled, one and six actors, idle and overlapping active expressions. Record graphics memory, median and 95th-percentile frame times over at least 1,000 measured frames per case. Compare old and new eight-control runs, then report full-library and 128-control costs separately.

## Assumptions

- 128 is a product target. Performance measurements establish costs without presuming a hardware limit or promising a speedup.
- Artists bake permanent fit adjustments before export. This feature adds no automatic baking or new expression ownership rules.
- Trial exports use separate outputs. Trial sources for Akane, Rei, Mari, Natsuki, Ren and Shiraishi are artist-prepared projects outside the repository; any missing source leaves SC-002 open until supplied. Production asset replacement and the complete cast visual and timing review belong to a later acceptance pass. Outstanding feature 106 checks remain open.
