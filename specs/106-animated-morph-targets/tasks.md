# Tasks: Animated Morph Targets

**Input** — [Spec](spec.md), [plan](plan.md), [research](research.md), [data model](data-model.md), [contract](contracts/morph-sidecar.md) and [quickstart](quickstart.md).

**Tests** — The spec requires timing comparisons, invalid inputs, linked and unrelated test pairs, visual checks and a warmed allocation measurement. Write the failing cases before the change they exercise. Keep private model files outside the repository.

## Format and path conventions

Paths start at the Sugoi root. [P] marks work that can proceed alongside the other named work in its batch after prerequisites. US1–US4 refer to the four user stories. Keep the single-file Blender add-on installable. Use existing F# test modules and compile order.

## Phase 1 — Setup

- [X] T001 [P] Establish the baseline with dotnet build Sugoi.fsproj and dotnet test test/Sugoi.Tests.fsproj. Record any existing failures and local prerequisites in specs/106-animated-morph-targets/quickstart.md.
- [X] T002 [P] Add standard-library test discovery in tools/tests/test_morphs.py and background fixture setup in tools/tests/blender_morphs.py. Register the local add-on, create temporary output directories and make failures exit nonzero.
- [X] T003 [P] Add reference integrity checks in tools/tests/check_cast.py for specs/106-animated-morph-targets/seated-reference.csv. Require 338 unique source frames per actor, the expected four actions, local offsets, finite weights and linked member counts 4, 2, 1 and 2 for Akane, Rei, Mari and Natsuki.

**Checkpoint** — Baseline known and synthetic fixtures runnable without the cast.

## Phase 2 — Foundational contracts

- [X] T004 [P] Define a tiny two-clip interchange fixture in tools/tests/test_morphs.py following specs/106-animated-morph-targets/contracts/morph-sidecar.md. Include linked members, two automatic controls, a manual control, one silent clip and a nonzero first-frame offset.
- [X] T005 [P] Add device-free fixture builders in test/TestSupport.fs for a matching IQM model, clip windows and v1/v2 companion bytes. Keep inputs independently specified so a converter error cannot redefine expected results.
- [X] T006 Add resolved MorphPlayback fields for automatic count and per-clip frame-major samples in world/Actor.fs. Add versioned Prime records and optional playback on ActorMorphs in world/ActorAsset.fs. Update construction sites in world/Assets.fs and test/CueTests.fs to default to absent playback for v1.
- [X] T007 [P] In tools/morphs_to_sugoi.py add bounded IQM mesh, vertex and animation table reads, version dispatch and exact file fingerprints. Preserve legacy CLI behaviour. Use T004 for truncated headers, duplicate names and stale pairs.
- [X] T008 [P] In world/ActorAsset.fs implement pure v2 validation of the contract, with tests in test/ActorTests.fs. Check identity, ownership prefix, counts, clip metadata, checked ranges, coverage, float validity and weight bounds before building shared tracks. Retain existing v1 filtering and rejection rules.

**Checkpoint** — Versions and boundaries agree. Complete T001–T008 before story integration.

## Phase 3 — US1 · Sit down and stand up in the fitted outfit (P1, MVP)

**Goal** — Play Akane’s four actions with a single automatic correction covering four garment pieces.

**Independent test** — Export the prepared Akane fixture, convert it and compare all 338 samples against the reference. Check all four members move together and hold across SitIdle.

### Tests

- [X] T009 [P] [US1] In tools/tests/blender_morphs.py create a hip-driven key with three dependent pieces, including thickness and different member names. Assert exact action timing, intermediate values, linked membership, neutral base and correct generated surfaces. Assert independent mesh coverage for each member object, including a material split and a shared grouped target.
- [X] T010 [P] [US1] In test/ActorTests.fs provide fixed-frame sampling for the numeric checks and verify a v2 clip at first, fractional, intermediate and last frames, a constant seated loop and the return to zero. Include a v1 manual-only actor and a no-sidecar actor.
- [X] T011 [P] [US1] In tools/tests/test_morphs.py assert successful conversion, exact clip block order, zero materialization, a changed IQM with equal vertex count, a missing required member and mismatched binary data. Remove the waistcoat buttons target while retaining all four tracks and coverage, repack with valid digests and verify rejection on both input and staged output. Cover misdirected and zeroed geometry, a named diagnostic and preservation of prior outputs.

### Implementation

- [X] T012 [US1] In tools/iqm_export_with_morphs.py resolve the Akane fixture’s skeletal action and driver chains, collect required members and capture evaluated weights in collectAnim after each frame change. Preserve final action identities and restore all source state on every exit.
- [X] T013 [US1] In tools/iqm_export_with_morphs.py evaluate the prepared rest base and unit corrections on isolated copies, suppress dynamic drivers only there, retain thickness and map evaluated vertices and loops through material splits and final IQM order. Reject invalid correspondence.
- [X] T014 [US1] In tools/iqm_export_with_morphs.py implement the shared grouping rule once for verified roots, comparing stored binary32 samples in binary64 across every frame within 0.0001, evaluate grouped targets together, derive independent per-object mesh coverage before target serialization, retain individual sample evidence, and publish versioned metadata and binary with final IQM identity. Stage output and report cancellation on failure.
- [X] T015 [US1] In tools/morphs_to_sugoi.py own v2 membership and numeric agreement checks, enforce the combined limit, translate mesh-relative ranges, pack frame-major blocks and emit the paired Prime manifest and binary. Verify intermediate coverage and reopen staged ranges and payloads per specs/106-animated-morph-targets/contracts/morph-sidecar.md before publication. Support --automatic-only, safe staged replacement and v1 input and output. Keep this validation and packing path shared with later mixed selection.
- [X] T016 [US1] In world/Assets.fs verify v2 against the loaded IQM and binary, resolve tracks once and reuse the existing morph upload and cleanup paths. Exercise isolated asset failure in test/AssetsTests.fs.
- [X] T017 [US1] In world/Actor.fs add a shared pose-and-correction entry point using the existing pooled SlotWindow traversal. Keep blendPose for skeleton-only callers. Sample the current clip using its local frame pair, clear zero contributions and preserve bind pose behaviour.
- [X] T018 [US1] In world/ActorRender.fs own reusable correction storage, derive initial and simulated weights before presentation and combine automatic and manual values in world/Actor.fs packing. Reserve the automatic prefix against manual writes. Keep the existing 48-byte payload for both passes. In Sugoi.fsproj and editor/Inspector.fs provide the opt-in Debug-only Local IQM frame selector per plan.md for T019. Verify boundary edits, no mutation on display and absence in normal Debug and Release.
- [ ] T019 [US1] In tools/tests/check_cast.py implement --character Akane. Read the IQM, intermediate JSON and binary for four member tracks, and final manifest and binary for the packed representative. Independently compare geometry coverage, absolute target ranges and payload bytes, reject the missing-buttons fixture, and check membership, clip identity and all 338 rows per quickstart.md. Run only the correction-only non-player demo with --automatic-only and the Akane matrix using the T018 validation build in specs/106-animated-morph-targets/quickstart.md. Record visual and numeric outcomes.

**Checkpoint** — Demonstrate the seated sequence without clothing cues. No changes to production actor files or shader capacity.

## Phase 4 — US2 · Export an outfit without losing its fit (P1)

**Goal** — Preserve the prepared mesh and capture every required key across the four different rigs.

**Independent test** — Use synthetic exports from standing and seated start frames. Compare source membership, evaluated surfaces and state restoration on success and failure. Repeat with artist-prepared copies.

### Tests

- [X] T020 [P] [US2] In tools/tests/blender_morphs.py cover legacy and layered actions, exact companion names, competing slot and companion, unrelated active actions, ordinary versus Desk actions, indirect and constant drivers, missing bindings, invalid drivers, cycles, unrelated equal samples, same names and a linked pair diverging by 0.001 on one frame and both binary32 threshold neighbours. Add an asymmetric equal-count permutation with known vertex and corner identities, plus a negative case with stripped identities and ambiguous mapping.
- [X] T021 [P] [US2] In tools/tests/test_morphs.py exercise mixed manual selections, duplicate and missing controls, empty targets, eight versus nine groups, overflow from automatic groups alone, both binary32 threshold neighbours, corrupted intermediate and final samples, tampered clips and interrupted publication.
- [X] T022 [P] [US2] In test/ActorTests.fs add an opt-in SUGOI_MORPH_FIXTURES check loading the converted cast outputs and comparing actual sampled weights with specs/106-animated-morph-targets/seated-reference.csv. Fail on missing or duplicate rows when enabled.

### Implementation

- [X] T023 [US2] In tools/iqm_export_with_morphs.py extend T012 to directly keyed channels and companion actions across supported Blender versions using specs/106-animated-morph-targets/contracts/morph-sidecar.md. Resolve exact owner and clip bindings and reject competing candidates. Union keyed and driven members over selected clips, reset unbound keys per clip, evaluate all drivers, retain distinct ordinary and Desk names and report ambiguous bindings.
- [X] T024 [US2] In tools/iqm_export_with_morphs.py extend driver provenance to multi-input and keyed roots, then feed T014 unchanged. Report member identities, empty targets and allowance. Reject more than eight automatic groups at export. Confirm independent controls and threshold outcomes in T020.
- [X] T025 [US2] In tools/iqm_export_with_morphs.py extend evaluated mapping for masks, subdivision, seams, normals, generated weights and modifier order. Remap the T020 permutation by verified provenance, reconstruct base and unit-target positions independently within 0.1 mm per vertex and reject the ambiguous case before publication. Exercise changed topology, two starting poses, restoration and partial-file cleanup in tools/tests/blender_morphs.py.
- [X] T026 [US2] In tools/morphs_to_sugoi.py add --list-morphs ownership reporting and manual selection retaining all automatic controls. Route mixed selections through T015 without duplicating validation or publication. Check the mixed quickstart and v1 selection.
- [ ] T027 [US2] In tools/tests/blender_morphs.py implement --cast for separate prepared directories. Extend tools/tests/check_cast.py to require all 1,352 samples and compare linked weights, output membership and geometry coverage for every actor. Run the T022 opt-in test and the full visual matrix for both export starting poses in specs/106-animated-morph-targets/quickstart.md and record any unresolved surface mismatch as blocking acceptance.

**Checkpoint** — Every prepared garment passes both export poses and all reference comparisons. No permanent-fit classification or baking.

## Phase 5 — US3 · Blend and preview corrections (P2)

**Goal** — Keep blended, paused and interrupted pose corrections synchronized for each actor.

**Independent test** — With a synthetic two-clip actor, verify 0.25 and 0.5 blends, no stale weight after removal and reactivation at Blender source frame 27 (local IQM frame 26) for the full-range SitDown fixture. Repeat with two independent instances.

### Tests

- [X] T028 [P] [US3] In test/ActorTests.fs cover missing tracks in the denominator, relative weights, fractional and cropped frames, single-frame clips, non-loop endpoints, loop wrap, disabled slots, no contributors and reactivation at Blender source frame 27 (zero-based local IQM frame 26 for the full-range Akane SitDown clip) with expected value 0.513381. Also test a crop starting at source frame 20 where the same sample is local frame 7.
- [X] T029 [P] [US3] In test/TestSupport.fs prepare two renderers sharing the same playback asset and independent scratch. In test/SwayTests.fs verify sway leaves the sampled correction and existing skeletal blending intact.

### Implementation

- [X] T030 [US3] In world/Actor.fs accumulate interpolated track values over every contributing window and divide by total contributing skeletal weight. Test zero-input clearing, clamping and slot-order independence without advancing a second clock.
- [X] T031 [US3] In world/ActorRender.fs recompute on paused edits, removals, fades and rebuilds using existing simulate timing. In test/ActorTests.fs verify two-instance isolation, initial state and zero-weight clocks without adding restart controls.

**Checkpoint** — The displayed correction follows the displayed pose with no one-frame lag.

## Phase 6 — US4 · Direct facial expressions during movement (P2)

**Goal** — Preserve editable manual expressions and make automatic controls visible and read-only.

**Independent test** — Hold a half-strength smile, sit and crossfade expressions. Verify unchanged clothing weights and rejection of a stale cue on either endpoint.

### Tests

- [X] T032 [P] [US4] In test/CueTests.fs cover manual add, remove, clamping, instant and timed cues, both invalid crossfade directions, zero manual choices and no partial writes. Preserve legacy v1 tests.
- [X] T033 [P] [US4] In test/CuePanelTests.fs verify manual-only choices for Morph and CrossFadeMorph on mixed, automatic-only and legacy assets while keeping existing animation choices.

### Implementation

- [X] T034 [US4] In world/ActorRender.fs expose current automatic values for inspection and keep manual lookup, set and removal restricted to manual indices. In state/CueEngine.fs validate both endpoints before capture or writes and report incompatible targets through existing diagnostics.
- [X] T035 [P] [US4] In editor/Inspector.fs display effective automatic values read-only and count only eligible manual controls for add, remove, empty and capacity states. Keep all edits runtime-only.
- [X] T036 [P] [US4] In editor/CueEditor.fs filter both morph choosers to manual names using a testable projection. Confirm the filtered lists in test/CuePanelTests.fs.

**Checkpoint** — Dialogue remains independently controllable and unsupported writes leave both endpoints unchanged.

## Phase 7 — Polish and cross-cutting checks

- [X] T037 [P] In test/ActorTests.fs use the warmed allocation helper from test/TestSupport.fs for 1,000 mixed pose and packing updates. Confirm no added allocations, asset reloads or new per-frame storage and verify existing pose and v1 payload tests.
- [X] T038 [P] Update tools/README.md and README.md with preparation, supported action bindings, automatic grouping, manual selection, capacity errors and paired asset migration. Document the existing playback rules and exclusions.
- [ ] T039 Run the full matrix in specs/106-animated-morph-targets/quickstart.md. Record build, xUnit, Python, Blender and cast outcomes, maximum error and front/side/back inspection of both passes. Flag missing evidence, retain unrelated assets and verify git status.

## Dependencies and execution order

**Phase dependencies** — T001–T003 → T004–T005 → T006 → (T007 and T008) → US1 → (US2, US3 and US4) → T037–T038 → T039. The two P1 stories form the first release gate. US3 and US4 can use synthetic fixtures after US1. Serialize edits to shared files.

**Within stories** — Start with each test batch. For US1, run T012–T015 in order. The loader and playback chain T016–T018 can use the agreed fixture independently. Join both at T019. For US2, T023–T025 and T026 meet at T027. T019 requires only T015’s automatic mode. The mixed export requires T026 and its cue walkthrough requires US4. Finish US3 in T030–T031 order. In US4, complete T034 before T035 and T036. Run the manual walkthrough after both editor changes.

### Parallel examples

| Story | Concurrent work after prerequisites |
|---|---|
| US1 | T009 Blender, T010 runtime and T011 converter cases |
| US2 | T020 action cases, T021 selection cases and T022 cast comparison |
| US3 | T028 sampling and T029 actor isolation setup |
| US4 | T032 cue cases with T033 chooser cases, then T035 Inspector with T036 picker |

## Implementation strategy

Deliver the US1 Akane demonstration first. Extend it to the full cast in US2. Use small device-free fixtures to finish blending and cue ownership independently. Run full visual and performance validation before acceptance. Keep expanded capacity, new playback commands and artist preparation outside the work.

| Coverage | Tasks |
|---|---|
| FR-001, FR-002, FR-003, FR-004, FR-005 | T009, T011–T015, T019–T020, T023–T025, T027 |
| FR-006, FR-007, FR-008 | T004–T008, T011, T015–T016, T021, T026 |
| FR-009, FR-010, FR-011 | T010, T017–T019, T028–T031 |
| FR-012 | T032–T036 |
| FR-013 | T037, T039 |
| SC-001, SC-002 | T003, T009, T011, T014–T015, T018–T019, T022, T025, T027, T039 |
| SC-003, SC-004, SC-005 | T028–T039 |

## Phase 8: Convergence

- [X] T040 Bind each automatic target to independently derived position and normal payload evidence in tools/iqm_export_with_morphs.py and check it in tools/morphs_to_sugoi.py before packing. In tools/tests/test_morphs.py swap offsets between two equal-sized targets with distinct deltas while retaining the binary digest and coverage. Require a diagnostic naming the group, object and mesh, and preserve prior outputs per FR-003 (partial)
- [X] T041 Preserve all contributing corner identities during vertex merging in tools/iqm_export_with_morphs.py. Split vertices whose unit normals diverge despite identical neutral attributes, or reject unsupported correspondence before publication. Add a shared-vertex seam fixture in tools/tests/blender_morphs.py checking both reconstructed normals per FR-003 (partial)
- [X] T042 Restore the exact original action and slot state in isolated and assign in tools/iqm_export_with_morphs.py, including an action with no selected slot when Blender auto-selects one on reassignment. In tools/tests/blender_morphs.py compare rig and key-owner bindings before and after successful and interrupted exports per FR-002 (partial)
- [X] T043 Validate integer field types before numeric comparison in tools/morphs_to_sugoi.py for version 2 counts, indices and offsets. Include the input asset and offending clip or member in errors. Cover a JSON boolean count on a single-frame clip and a floating-point index in tools/tests/test_morphs.py per FR-007 (partial)
- [ ] T044 Complete the outstanding visual portions of T019, T027 and T039 using artist-prepared copies and the Debug validation build. Record the Akane demo and matched front, side and rear views for both starting poses and both render passes for all four actors in quickstart.md. Record and resolve new garment defects before acceptance per SC-002 (partial)
- [ ] T045 Exercise a successful timed manual crossfade on a mixed actor in test/CueTests.fs through SitDown, SitIdle and StandUp, including pause and interruption. Check both manual weights and the automatic correction on the same updates within 0.0001 and record the live walkthrough alongside T039 per SC-003 (partial)

## Phase 9: Convergence

- [X] T046 Reject v1 declarations carrying v2 automatic ownership or required tracks before listing or selecting manual controls in tools/morphs_to_sugoi.py. In tools/tests/test_morphs.py use a genuine v1 fixture for legacy selection and verify that changing only the animated fixture version to 1 cannot silently discard corrections or replace prior outputs per FR-008 (partial)
- [X] T047 Check exact companion KEY slot ownership in Capture in tools/iqm_export_with_morphs.py. Reject an explicit association with a different owner even when the intended owner has an identical key path. Exercise two owners with matching key names in tools/tests/blender_morphs.py and report the clip, intended object and conflicting slot while retaining unambiguous companions per FR-004 (partial)
- [X] T048 Validate explicit animated crop bounds and frame rates in collectAnims in tools/iqm_export_with_morphs.py before sampling. Preserve defaults for omitted options. Test malformed bounds and nonnumeric rates in tools/tests/blender_morphs.py and require a clip-specific diagnostic, state restoration and no publication per FR-004 and SC-004 (partial)
- [ ] T049 Use the Phase 8 exporter with fresh per-target evidence when completing T044. Record the two-start fitted surface and outline comparisons in quickstart.md and reconcile T019, T027 and T039 against the same evidence per SC-002 (partial)
- [ ] T050 Complete the live portion of T045 with the mixed Akane asset. Record paused, interrupted and resumed expression and correction values in quickstart.md alongside the editor and gameplay results for T039 per SC-003 (partial)

## Phase 10: Convergence

- [X] T051 Reject v1 runtime manifests containing v2 playback or pairing fields in world/ActorAsset.fs before readCompanion can expose clip-owned controls as manual. Check top-level field names structurally. In test/ActorTests.fs change only the version of a valid animated companion and require an actionable error. In test/AssetsTests.fs verify isolated rejection and continued loading of genuine v1 Akane and Shinji assets per FR-006, FR-007 and FR-012 (partial)

Outstanding acceptance remains tracked by T049 and T050. Reuse their evidence for T019, T027, T039, T044 and T045.

## Phase 11: Convergence

- [X] T052 Validate field presence and uniqueness structurally in world/ActorAsset.fs before Prime can default missing values or collapse duplicates. Reject ambiguous version declarations and require each mandatory v2 field exactly once in the manifest, morph, target and clip records. Respect conditional normal offsets and genuine v1 compatibility. In test/ActorTests.fs remove Index 0, FirstFrame 0 and PositionOffset 0 individually and test both orders of conflicting duplicate Version and Index fields. Verify actionable field diagnostics and per-asset isolation in test/AssetsTests.fs per FR-007 and SC-004 (partial)
- [X] T053 Reject duplicate JSON property names before dictionary construction in tools/morphs_to_sugoi.py, including nested records. In tools/tests/test_morphs.py exercise raw JSON with conflicting version keys and duplicated target or track offsets in both orders. Verify listing and conversion identify the asset and offending key, preserve prior outputs and accept identical field names in separate records per FR-007 and SC-004 (partial)

The fitted comparison and live walkthrough remain tracked by T049 and T050.
