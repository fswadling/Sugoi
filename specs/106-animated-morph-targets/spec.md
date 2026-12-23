# Feature Specification: Animated Morph Targets

**Feature Branch**: `main` (feature directory `106-animated-morph-targets`)

**Created**: 2026-12-23

**Status**: Draft

**Input**: Capture the first feature from the animated shape-key proposal. Carry authored clothing corrections through export, play them with the character’s motion and retain independent facial expressions.

## Clarifications

### Session 2026-12-23

- Q: Who bakes permanent shape-key adjustments? → A: The artist bakes them into the base mesh before export. Exporter classification and baking of permanent adjustments are outside feature 106.
- Q: Should the exporter automatically capture every shape key animated by a Blender action or driver? → A: Yes. Include all animated and driven keys automatically, with no individual exclusions. Manual expressions remain separately selectable.
- Q: Should the exporter automatically group shape keys driven by the same underlying control? → A: Yes. Linked keys share one morph slot when their weights match across every exported frame. Unrelated keys stay independent.
- Q: Should feature 106 add one-shot playback and restart controls? → A: Defer both to a separate feature. Shape keys follow the existing skeletal playback position.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Sit down and stand up in the fitted outfit (Priority: P1)

An animator exports Akane’s seated sequence. A scene author plays it without writing clothing cues. The skirt moves out of the way as Akane sits. The waistcoat, edging and buttons follow together, hold their fitted shape while she sits and return to their standing fit as she rises.

**Why this priority** — A character can move correctly and still look broken when the clothing correction is missing. This is the smallest useful end-to-end demonstration.

**Independent Test** — Export Akane without manually grouping keys. Verify that the skirt, waistcoat, edging and buttons share one seating control, then play Idle, SitDown, SitIdle and StandUp in order. Compare against the source poses and [reference weights](seated-reference.csv).

**Acceptance Scenarios**

1. **Given** a standing actor with SitDown at its first frame, **when** SitDown plays, **then** the correction starts at zero, passes through the authored intermediate values and reaches full strength with the seated pose.
2. **Given** a looping SitIdle, **when** it repeats and then StandUp plays, **then** all linked parts stay corrected across the loop and return together to zero by the end of StandUp.
3. **Given** Akane and Rei at source frame 27 of their respective SitDown actions, **when** the author compares their weights, **then** Akane reads approximately 0.513381 and Rei 0.899808. Both follow their own fitted timing.
4. **Given** all four linked weights are correct, **when** the waistcoat buttons lose their geometry target during conversion, **then** validation identifies the missing piece and blocks publication even though the other three pieces move correctly.

---

### User Story 2 - Export an outfit without losing its fit (Priority: P1)

A character artist starts with a fitted base mesh, chooses the actions and manual expressions, and exports every animated and driven key automatically. They can see which controls follow motion and which they can direct manually.

**Why this priority** — A reliable export protects the artist’s work, especially where masks remove fabric or garment thickness adds surfaces.

**Independent Test** — Compare the exported base and full correction with the fitted source for Rei’s sleeves, Akane’s waistcoat and Natsuki’s jacket. Test a deliberately incompatible garment separately.

**Acceptance Scenarios**

1. **Given** sleeves already fitted in the base mesh and an animated drape, **when** the artist exports from a seated frame and again from a standing frame, **then** both exports have the same base sleeve fit and the same drape at each matching clip frame.
2. **Given** pieces driven by the same underlying control, **when** their weights agree throughout the export, **then** the exporter automatically groups them into one named control, even across different objects and key names. Unrelated keys remain separate even if their names and sampled weights match.
3. **Given** an invalid driver or a garment whose changing geometry prevents reliable correspondence, **when** export runs, **then** the artist receives a diagnostic identifying the affected object or control and cause. The failed export cannot be mistaken for a valid new asset.
4. **Given** keys animated directly by an exported action, driven indirectly by another key, or held constant by a driver, **when** the artist selects only the manual expressions, **then** every animated and driven key is included without individual selection. The artist cannot exclude one through the manual selection.

---

### User Story 3 - Blend and preview corrections (Priority: P2)

A scene author previews transitions at different speeds, pauses the scene and changes the relative influence of clips. Clothes follow the displayed pose without requiring a separate timing adjustment.

**Why this priority** — Authors need transitions and interruptions to be predictable across the editor and gameplay.

**Independent Test** — Blend two clips with known correction values, pause at a fractional frame, change the blend, remove both clips and compare two instances of the same character.

**Acceptance Scenarios**

1. **Given** Idle without a seating track and SitIdle at full correction, **when** their relative contributions are 3 to 1, **then** the effective correction is 0.25. A paused change to equal contributions displays 0.5 without advancing the clips.
2. **Given** a partially seated actor, **when** the author switches directly to an uncorrected clip or removes all contributing clips, **then** the previous correction clears on that pose update.
3. **Given** two instances of one character, **when** one sits while the other walks, **then** each displays only its own correction, including after either instance is rebuilt.
4. **Given** Akane’s enabled SitDown clip advances at zero weight to source frame 27 while Idle plays, **when** the author pauses and gives SitDown full weight and Idle zero weight, **then** the pose switches to Blender source frame 27 (local IQM frame 26 for this full-range export) and the seating correction reads 0.513381 within 0.0001.

---

### User Story 4 - Direct facial expressions during movement (Priority: P2)

A dialogue author can make a seated character smile, blink or speak using the familiar morph controls. They can inspect the clothing correction without accidentally taking control of it.

**Why this priority** — Existing dialogue and expression direction must remain usable throughout the animation.

**Independent Test** — Run a manual expression and an expression crossfade during a seated sequence. Repeat the expression test with an existing manual-only character.

**Acceptance Scenarios**

1. **Given** a smile at half strength, **when** the actor sits and stands, **then** the smile stays at half strength until changed. Crossfading between expressions leaves the clothing timing unchanged.
2. **Given** a clip-controlled correction, **when** the author inspects it, **then** its current weight is visible and read-only. Manual cue pickers exclude it. A previously authored cue targeting it reports the problem and leaves both controls in a crossfade unchanged.
3. **Given** a character with an existing manual-only sidecar or no morphs, **when** loaded without re-export, **then** movement, expression controls and appearance match prior behaviour.

### Edge Cases

- A one-frame clip holds its value. A looping clip interpolates from its last frame to its first. A non-looping clip holds its endpoint. A cropped export starts with the selected first frame.
- A directly keyed shape belongs to a skeletal clip through its action slot or an unambiguous companion action for that clip and object. Two competing bindings must stop export and identify both candidates. A leftover active action from another clip must have no effect.
- A missing authored track on a valid clip means zero. The exported data must include those zeros. Missing serialized samples are invalid. A track referencing a missing clip or control makes the sidecar invalid.
- All-zero tracks and constant tracks must reproduce their authored values. A correction held at full strength throughout SitIdle remains clip-controlled.
- Two clips with similar names, such as Akane’s ordinary and Desk actions, must keep distinct timing. Ambiguous exported identities must be reported.
- If two keys share a source but differ by more than 0.0001 in even one exported frame, they must use separate controls. Invalid drivers remain export errors.
- Selecting eight manual expressions plus one required correction exceeds this feature’s limit. The author must be told how many manual expressions will fit. If automatic controls alone exceed eight, export fails and identifies them.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** — Artists MUST be able to distinguish automatically included clip-controlled corrections from separately selected manual morphs. Export MUST identify both sets of controls and affected pieces and report missing or empty requested controls.
- **FR-002** — The starting pose at export MUST have no effect on the base or sampled tracks. Export MUST restore the artist’s original frame, action, pose and control settings on success and failure.
- **FR-003** — Export MUST preserve correspondence between each correction and its intended garment surfaces, including visible effects of masks, added thickness, subdivision and material seams. An equal vertex count alone MUST NOT establish correspondence. A reordered target MUST reproduce the intended surface or be rejected before publication. Every affected garment surface MUST retain its intended displacement after conversion. Missing, misdirected or changed geometry MUST block publication and identify the control and affected piece. Unsupported changes MUST stop export with an actionable diagnostic.
- **FR-004** — Export MUST automatically include every shape key on exported objects animated by any exported action or controlled by a driver, including indirect drivers. Individual exclusions MUST NOT be available. Export MUST resolve each directly keyed shape against its owning object and the full selected action identity, reject ambiguous or invalid bindings and keep ordinary and Desk actions distinct. Export MUST capture their evaluated weights at every exported skeletal frame for the same action, range and timing. Playback MUST work without the source scene or its scripts.
- **FR-005** — Export MUST automatically group keys that share a verified driver source directly or through a chain of linked controls and whose maximum weight spread, measured on the same rounded values stored in the sidecar, is at most 0.0001 at every frame of every exported clip. Each group MUST count as one logical morph before the capacity check. Names or matching samples alone MUST NOT establish linkage. Keys with different valid timing MUST remain independent. Conversion MUST reject a group that contains conflicting weights.
- **FR-006** — The existing actor sidecar workflow MUST support version 2 animated morph data paired with its exact IQM export. Existing version 1 manual assets and actors without sidecars MUST continue working unchanged.
- **FR-007** — Conversion and loading MUST reject unsupported versions, mismatched models, ambiguous or missing references, malformed ranges, invalid sample counts, non-finite or out-of-range samples and incomplete data. Diagnostics MUST name the asset and offending data. Unrelated valid actors MUST remain available.
- **FR-008** — Manual selection MUST retain all automatic controls and MUST NOT reclassify them as manual. A missing automatic control MUST block conversion. The combined limit remains eight logical controls per asset, including manual and animated controls. A ninth MUST fail visibly without dropping another control. *(Capacity limit superseded by spec 107 FR-001: up to 128 logical controls. Historical acceptance evidence is unchanged.)*
- **FR-009** — Each actor MUST sample corrections at its current skeletal playback position in preview and gameplay, including playback speed, pauses, fractional frames, looping and endpoint behaviour. Intermediate weights MUST interpolate linearly between the same adjacent frames as the pose. Under spec 036, an enabled clip continues advancing during playback at zero weight. Restoring its weight MUST use its current frame without restarting either the clip or its corrections.
- **FR-010** — Effective clip weights MUST use the weighted mean across all enabled, positive-weight clips contributing a pose. Missing tracks contribute zero with their clip’s weight included in the total. No contributing clips MUST yield zero. A switch, removal or interrupted fade MUST take effect on the same pose update.
- **FR-011** — Corrections MUST deform the fitted garment with its associated bones and appear consistently on the visible surface and outline. Separate actor instances MUST retain independent weights. A rebuilt actor MUST derive corrections from its current clips and reset temporary manual edits.
- **FR-012** — Each dynamic control MUST have exactly one owner. Manual controls MUST preserve existing add, adjust, remove, clamping, Morph and CrossFadeMorph behaviour. The Inspector MUST show effective animated values read-only. Manual cue selection MUST exclude animated controls. Invalid manual requests MUST report the conflict without partial writes.
- **FR-013** — Playback MUST preserve the existing shared-asset and steady-state allocation guarantees of specs 023, 036 and 037. Repeated playback MUST require no per-frame asset reloads or new temporary allocations for morph sampling.

### Key Entities

- **Fitted base** — The artist-prepared mesh with animated corrections and manual expressions at zero.
- **Morph control** — A named change affecting one or more pieces, owned by a clip or by the author, with strength from zero to one.
- **Morph track** — One clip’s sequence of strengths for a control, aligned to the exported motion.
- **Actor sidecar** — The companion data describing an exported actor’s available controls, affected surfaces and tracks.
- **Effective weight** — The current strength seen on one actor after blending or manual direction.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** — All 1,352 reference samples across four characters and four actions match within 0.0001. Akane’s four linked pieces use one slot and agree within that tolerance. A test pair with matching weights and unrelated sources uses two slots, as does a linked pair that differs by 0.001 on one frame. Each complete sequence plays without a manually timed clothing cue.
- **SC-002** — At the standing, sitting, seated and rising frames listed in the [visual comparison matrix](quickstart.md#visual-comparison-matrix), front, side and rear comparisons show no new visible garment gaps, exposed legs through fitted skirts, detached trim or displaced buttons relative to the source. Exports started from seated and standing poses reproduce the same prepared base. The equal-count reorder fixture must reject an untraceable permutation and reproduce a traceable one within 0.1 mm per vertex. A test-only build must allow the reviewer to select each exact local frame while paused without a debugger. The selector must be absent from ordinary builds.
- **SC-003** — The blend, pause, loop, endpoint, interruption, zero-weight reactivation and two-instance scenarios in stories 1 and 3 pass with no frame of stale correction. Manual expressions retain their requested weights within 0.0001 during the same sequence.
- **SC-004** — Both existing manual-only actors, Akane and Shinji, and a no-morph actor pass their prior playback checks without re-export. All invalid examples in FR-001 through FR-008 and FR-012 produce actionable feedback without silently changing the requested result.
- **SC-005** — After warm-up, 1,000 consecutive pose updates with manual and animated controls active complete without additional temporary allocations attributable to correction playback or repeated asset loading.

## Assumptions

- The artist bakes permanent adjustments into the mesh before export. Detecting, classifying, validating or baking those adjustments is outside this feature.
- This extends specs 036 and 037 and retains the cue behaviour of 066, 080 and 088. Editor controls remain temporary. No change to scene persistence or undo is required.
- The reference records ordinary full-range actions from the saved Akane, Rei, Mari and Natsuki Blender files. Source frames start at one. The reference’s local frame column assumes no cropping or resampling. The checked-in Akane asset has only Idle and Jog, so the seated demonstration requires a separate matched export.
- Crossfades blend authored track values. For nonlinear motion, the authored SitDown and StandUp clips are the reference transitions.
- One-shot playback and restart controls are deferred to a separate feature. Validation may position a paused test actor at an exact frame. Gameplay timing and loop settings remain unchanged.
- Larger morph libraries, changes to skeletal slot capacity, alternative import workflows, manual overrides of animated controls and live execution of authoring scripts are outside this feature.
