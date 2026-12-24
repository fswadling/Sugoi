---
description: "Task list for Embedded Morph Data in IQM Models"
---

# Tasks: Embedded Morph Data in IQM Models

**Input**: Design documents from `/specs/109-embedded-morph-data/`

**Prerequisites**: [plan.md](./plan.md), [spec.md](./spec.md), [research.md](./research.md), [data-model.md](./data-model.md), [IQM extension contract](./contracts/iqm-morph-extension.md), [conversion contract](./contracts/morph-conversion.md), [quickstart.md](./quickstart.md)

**Tests**: Required by the specification's acceptance scenarios and the repository's existing verification workflow. Add or update the listed tests before relying on the corresponding implementation; keep device-free tests separate from interactive and migration-checks.

**Organization**: Tasks are grouped by user story so each increment is independently testable. User Story 1 is the authoring MVP; User Stories 2 and 3 complete runtime parity and the one-time cast migration; User Story 4 verifies the direct-load guarantees.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on incomplete tasks)
- **[Story]**: `US1`–`US4` from `spec.md`; absent for Setup, Foundational and Polish phases
- Every task names its files. Paths start at the Sugoi repository root.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Preserve the migration baseline and add independent format-test fixtures before changing production code.

- [X] T001 Capture the pre-migration baseline for the current morph-bearing actors (`assets/actors/{Akane,Shinji,Natsuki,Rei}`): copy the IQM, `.morphs`, `.morphs.bin` and manifest to a scratch location outside the working tree; record control names and order, automatic/manual split, sample-frame weights, file hashes and visible appearance notes in `specs/109-embedded-morph-data/migration-baseline.md` (SC-003, US3).
- [X] T002 [P] Add independent Python test helpers and fixtures for the `SUGM` IQM extension in `tools/tests/test_embedded_iqm.py`: an extension-node reader/writer, a payload parser independent of `tools/morphs_to_sugoi.py`, synthetic base IQMs with and without extensions, and contract tests for header/table offsets, 4/16-byte alignment, name/clip/geometry/sample checks and read-back verification (contracts/iqm-morph-extension.md).

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Implement the shared payload format, IQM extension walk, flat playback representation, embedded parser and slice-upload path that every user story depends on.

- [X] T003 Implement the `SUGM` payload packer and IQM extension writer in `tools/morphs_to_sugoi.py`: port the existing sparse geometry rules (per-vertex offsets, padded `B`, ascending control records, zero-pair omission, normal-only/subnormal retention), build name/clip/flat-sample tables and the 64-byte header, append an extension node while preserving all base IQM bytes/offsets, update `num_extensions`/`ofs_extensions`/`filesize`, reject an existing `SUGM` node, and verify the written model by independent read-back. Make `tools/tests/test_embedded_iqm.py` pass (FR-002, FR-003, FR-007, FR-009; contracts/iqm-morph-extension.md).
- [X] T004 [P] Implement the IQM extension-list walk in `core/Iqm.fs` as bounded `Extension` views (name FourCC, absolute data offset, byte length) without changing `Iqm.Model`; skip unknown names, reject malformed/truncated nodes and duplicate discovery is left to the payload parser. Add tests in `test/IqmTests.fs` for no extension, unknown extensions, multiple nodes and malformed offsets, and confirm the unmodified `Iqm.decode` still loads geometry, joints and animations from a model carrying `SUGM` or an unrelated extension (FR-002, FR-007, SC-006).
- [X] T005 [P] Change `Actor.MorphPlayback` in `world/Actor.fs` to the flat representation `{ AutomaticCount; Samples : float32 array; ClipOffsets : int array }`, update `blendWithMorphs` indexing to `ClipOffsets.[anim] + frame * AutomaticCount + control`, and adapt `world/ActorRender.fs` and the existing `MorphPlayback` construction sites in `test/TestSupport.fs`, `test/ActorTests.fs`, `test/CueTests.fs` and `test/McpTests.fs` to the new shape while preserving their expected values (FR-005, FR-006; data-model.md).
- [X] T006 Add F# payload fixture helpers in `test/TestSupport.fs` and parser/validation tests in `test/ActorTests.fs` for the embedded contract: valid payload, header/table bounds and alignment, duplicate `SUGM`, names, clip coverage/sample ranges, the zero-automatic/manual-only sample-offset rule (`samplesCount == 0`, all `sampleOffset == samplesOffset`, aligned `samplesOffset`), geometry offset/record bounds, and zero-control handling (FR-007; contracts/iqm-morph-extension.md).
- [X] T007 Implement the embedded payload parser and validation in `world/ActorAsset.fs`, adding `EmbeddedMorphs` (names, count, automatic count, flat playback, entry base, geometry byte slice) alongside the legacy morph manifest types/parser and `buildMorphGeometry`, which remain temporarily until final removal in T021. Enforce the full validation list in data-model.md and return parsed data before GPU acquisition; fail loudly with a cause (FR-001, FR-007, FR-009; contracts/iqm-morph-extension.md). Make T006 tests pass.
- [X] T008 [P] Add an offset/length slice upload path in `render/Gpu.fs` (extend `uploadBufferOnce`/`createStorageBuffer` or add an overload) so a geometry byte range in the IQM byte array can be uploaded without `Array.sub`; verify the existing mesh/bone upload callers are unchanged.
- [X] T009 Update `world/Assets.fs` to add the embedded morph load path: call the embedded parser on `iqmBytes` after `Iqm.decode`, upload the geometry slice through T008, and preserve the existing rollback/release/dummy-binding rules. Use embedded data when present and retain the legacy `Manifest.Morphs`/sidecar preparation path only for current actors until the cast migration and final removal in T021. Keep the `ActorMorphs` shape and `AutomaticCount` derivation (FR-004, FR-005, FR-011; data-model.md).

**Checkpoint**: The extension format, parser and slice-upload path exist; the remaining story work is conversion CLI, playback/editor acceptance, migration and legacy removal.

---

## Phase 3: User Story 1 - Export one self-contained actor model (Priority: P1) 🎯 MVP

**Goal**: The single shared converter turns raw exporter intermediates plus a base IQM into one finished IQM with the embedded morph library, with no morph sidecar deliverables.

**Independent Test**: Convert v1 and v2 source fixtures with `tools/morphs_to_sugoi.py`; verify one IQM with a valid `SUGM` extension, control order and limits, atomic failure behaviour, no `.morphs`/`.morphs.bin` outputs and unchanged base geometry/animation.

### Tests for User Story 1

- [X] T010 [P] [US1] Add converter acceptance tests in `tools/tests/test_morphs.py` for the embedded output: v1 manual and v2 animated sources, automatic/manual order, `--morphs`/`--automatic-only`/`--list-morphs`, 128-control and empty-key boundaries, zero-control/no-shape-key output, invalid/stale sources, already-embedded rejection, atomic failure preserving the previous model, and no sidecar outputs (FR-001, FR-003, FR-004, FR-009, SC-001; contracts/morph-conversion.md).

### Implementation for User Story 1

- [X] T011 [US1] Rewrite the CLI/main flow and output publishing in `tools/morphs_to_sugoi.py`: read `morphs.json`/`morphs.bin` and the base IQM, run the existing v1/v2 source validation before any write, select and pack controls through T003, write the embedded IQM atomically (default in-place, `-o/--out` alternative, `--force` for a distinct existing output), remove `--bin-out` and `.morphs`/`.morphs.bin` output modes, reject an input already carrying `SUGM`, and keep listing read-only. Make T010 pass (FR-001, FR-009; contracts/morph-conversion.md).
- [X] T012 [P] [US1] Update `tools/tests/blender_morphs.py` and `tools/tests/check_cast.py` to expect the converter's embedded IQM output and the absence of sidecar deliverables; keep the exporter/extractor raw `morphs.json`/`morphs.bin` intermediates as scratch and update help text in `tools/iqm_export_with_morphs.py`, `tools/gltf_to_iqm.py` and `tools/extract_gltf_morphs.py` so they do not direct users to install sidecars (FR-009, FR-012).
- [X] T013 [US1] Run the US1 acceptance checks from [quickstart.md](./quickstart.md) against the converter tests and fixtures; verify control order, representative weights, atomic failure preservation and absence of sidecar outputs, and record the observed result in `specs/109-embedded-morph-data/quickstart.md` or the baseline log if any check is unavailable.

**Checkpoint**: US1 is independently testable and produces one self-contained actor model.

---

## Phase 4: User Story 2 - Play morphs with unchanged behaviour (Priority: P1)

**Goal**: Embedded actors expose the same controls and playback semantics as sidecar actors across Inspector, cues, preview and gameplay.

**Independent Test**: Load an embedded actor fixture, inspect controls, and play seated/standing clips with manual expressions, crossfades, pauses, fractional frames, looping, two instances, rebuild and the 128-control overlap case.

### Tests for User Story 2

- [X] T014 [P] [US2] Extend `test/ActorTests.fs` and `test/TestSupport.fs` with embedded-library playback tests: control names/order and automatic/manual split, flat `Samples` indexing at every clip/frame/control, paused/fractional/looped/endpoint/blended/missing tracks, independent instances, rebuild reset, dummy binding/no-morph assets, the 128-control overlap assertions, a 1,000-frame warm-playback zero-morph-allocation check and the unweighted-control skip (FR-006, FR-011, SC-005; data-model.md).
- [X] T015 [P] [US2] Update `test/CueTests.fs` and `test/McpTests.fs` for embedded actors: manual control addressability, automatic read-only rejection, crossfade endpoint ownership errors with no partial writes, actor catalogue control names and catalogue entries; verify `editor/Inspector.fs`, `editor/CueEditor.fs` and `mcp/Tools.fs` consume the unchanged `ActorMorphs` shape without sidecar assumptions (FR-004, FR-006).

### Implementation / acceptance for User Story 2

- [X] T016 [US2] Verify and complete runtime playback integration in `world/ActorRender.fs`, `world/Actor.fs`, `world/Assets.fs` and `editor/Inspector.fs` after T007/T009/T014/T015: automatic weights sized by `AutomaticCount`, manual capacity `Count - AutomaticCount`, `EntryBase` passed to the shader payload, independent per-instance slots, and no shader/binding change. Fix any remaining sidecar or per-clip-sample assumptions (FR-006, FR-011).
- [X] T017 [US2] Run the US2 playback/editor checks from `quickstart.md` with an embedded actor fixture (Inspector read-only automatic controls, manual expression/crossfade, seated sequence, second instance, reset); compare weights within 0.0001 and visible surface/outline against the baseline or synthetic reference, and record the evidence in `quickstart.md`.

**Checkpoint**: US1 and US2 behave as before with embedded data.

---

## Phase 5: User Story 3 - Migrate the existing cast without source files (Priority: P1)

**Goal**: Convert the current Akane/Shinji (v1) and Natsuki/Rei (v2) IQM+sidecar pairs to embedded models, remove the sidecars and manifest `Morphs` fields, then delete the temporary migration and legacy reading code.

**Independent Test**: Run the temporary migration over `assets/actors`, confirm all four models carry one `SUGM` extension and no sidecars remain, and compare controls, automatic/manual split, sampled weights and appearance to T001's baseline.

### Tests for User Story 3

- [X] T018 [P] [US3] Add temporary migration tests in `tools/tests/test_migrate_sidecars.py` for v1 and v2 pairs: validation of ranges/clips/samples and v2 hashes, conversion equivalence of controls/deformations/tracks, manifest `Morphs` removal while retaining `Id`/`Name`/`Model`/`Portraits`/`Textures`/`Sway`, deletion of both sidecars, and failure leaving the model/manifest/sidecars untouched (FR-008, SC-003, SC-004).

### Implementation for User Story 3

- [X] T019 [US3] Implement the temporary `tools/migrate_morph_sidecars.py`: discover manifests under the actors root that declare `Morphs`, read each IQM and legacy `.morphs`/`.morphs.bin`, apply v1 structural/range checks or v2 identity/mesh/clip/sample checks equivalent to the removed runtime resolver, invoke T003's packer/writer to build the embedded IQM, atomically replace the model, remove only the `Morphs` field from the manifest, delete both sidecars on success, and isolate failures. Make T018 pass (FR-008).
- [X] T020 [US3] Run the migration over `assets/actors/{Akane,Shinji,Natsuki,Rei}`; verify each IQM has exactly one `SUGM` extension, each manifest retains its other fields with no `Morphs`, and no `.morphs`/`.morphs.bin` files remain. Compare control names, ordering, automatic/manual split, sampled weights within 0.0001 and posed appearance against `migration-baseline.md`; record the conversion and comparison in that file and `quickstart.md` (FR-008, SC-003).
- [X] T021 [US3] Delete `tools/migrate_morph_sidecars.py`, `tools/tests/test_migrate_sidecars.py`, the legacy morph parser/types/sidecar path, the manifest `Morphs` field/fallback and all remaining legacy test fixtures/comments in `world/ActorAsset.fs`, `world/Assets.fs`, `test/*` and `tools/tests/*`; update or remove old sidecar tests so the suites stay green, retaining the adapted `tools/tests/check_cast.py` from T012 as the embedded cast checker. Ensure the runtime and converter cannot read `.morphs`/`.morphs.bin` or accept a manifest `Morphs` field, and confirm old sidecar assets are rejected/fail loudly if reintroduced (FR-004, FR-008, FR-012).

**Checkpoint**: The current cast is single-file and the old system is gone; no legacy reader remains.

---

## Phase 6: User Story 4 - Load morph data directly from the model (Priority: P2)

**Goal**: Prove the runtime reads the embedded library directly from the model file without sidecar work, raw-delta expansion, repacking or per-clip copies, and rejects malformed models without affecting other actors.

**Independent Test**: Load a fixed embedded actor and inspect opened files, uploaded geometry bytes, flat sample storage and malformed-payload isolation; verify unknown/no-extension models remain morphless and legacy manifests fail.

### Tests for User Story 4

- [X] T022 [P] [US4] Extend `test/AssetsTests.fs` and `test/IqmTests.fs` with direct-load cases: an embedded actor opens only its model, geometry upload length/bytes equal the stored `B`+`P` block, samples are decoded once into flat `Samples` with `ClipOffsets`, unknown/no extension models load without morphs, duplicate `SUGM`/malformed payloads are isolated with asset id and cause, a manifest declaring `Morphs` is rejected, and the existing two-instance shared-upload test asserts zero duplicated deformation bytes for the second instance (FR-005, FR-007, FR-010, FR-011, SC-002, SC-004, SC-005).

### Implementation / verification for User Story 4

- [X] T023 [US4] Audit and complete the direct-load path in `world/Assets.fs`, `world/ActorAsset.fs`, `render/Gpu.fs` and `world/Actor.fs`: ensure no companion file open, no symbolic metadata parse, no raw-delta array, no deformation repack and no per-clip `Array.sub` remain; pass the IQM geometry slice to T008's upload path, decode the sample block once into flat `MorphPlayback`, and keep release/rollback behavior. Fix any remaining mismatch found by T022 (FR-005, FR-007, FR-011).
- [X] T024 [US4] Run the SC-002/SC-004 validation matrix from `quickstart.md` over the embedded cast and synthetic malformed payloads: record file opens, uploaded deformation bytes/length, flat sample size, shared-upload/second-instance zero duplication, unweighted-read skip, failure diagnostics, unrelated-actor survival and no-fingerprint/stale-geometry rejection; record the evidence in `quickstart.md`.

**Checkpoint**: US4's direct-load guarantees are verified; all user stories are independently functional.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, cleanup and final acceptance evidence.

- [X] T025 [P] Update `README.md`, `assets/README.md` and `tools/README.md` for the single-file workflow: converter usage and defaults, manifest fields without `Morphs`, raw intermediates as scratch, migration record, IQM extension compatibility and removal of sidecar instructions/ignore notes.
- [X] T026 [P] Remove dead comments/imports/tests and stale sidecar terminology across the changed files; verify `Sugoi.fsproj` compile order, zero-warning build, `git`/asset checks for no `.morphs`/`.morphs.bin` and no `Morphs` manifest field.
- [X] T027 Execute the full validation guide in [quickstart.md](./quickstart.md) (`python3 -B -m unittest discover -s tools/tests -p 'test_*.py'`, `dotnet test test/Sugoi.Tests.fsproj -c Release`, the interactive smoke check and migration evidence); reconcile SC-001 through SC-006, leave unavailable external checks explicitly open and report the final status.

---

## Dependencies & Execution Order

- **Setup (Phase 1)** → **Foundational (Phase 2)** → **US1 / US2 / US3 / US4** → **Polish (Phase 7)**.
- T002 supplies independent format fixtures; T003 depends on T002. T004 can follow T002/T003 and enables T007. T005 supplies flat playback used by T006/T007/T014. T006 precedes T007; T008 is independent of T007 but precedes T009. T009 depends on T004, T007 and T008.
- T010/T011 (US1) depend on T003; T012 depends on T011; T013 closes US1. T014/T015 (US2) depend on T005/T007/T009; T016–T017 depend on T014–T015. T018/T019 (US3) depend on T003 and T011; T020 depends on T019; T021 depends on T020 and T009. T022–T024 (US4) depend on T007–T009, T014 and T021; T025–T027 close the feature after all stories.
- Tasks marked [P] touch different files from other currently available [P] tasks; do not parallelize tasks that edit the same test or source file.

---

## Parallel Examples

- **Setup**: T001 (baseline document and scratch copy) and T002 (new Python format test file) use different files.
- **Foundational**: T004 (IQM walk and `test/IqmTests.fs`) and T008 (`render/Gpu.fs`) can proceed alongside T003/T005 where file scopes do not overlap.
- **US1**: T010 (converter tests in `tools/tests/test_morphs.py`) and T012 (fixture/doc updates) can run independently once their prerequisites are satisfied.
- **US2**: T014 (Actor/TestSupport tests) and T015 (Cue/MCP tests) use different test files.
- **US3**: T018 (temporary migration tests) and T019 (migration script) must remain sequential for test-first development; T020 needs both.
- **US4**: T022 (direct-load tests) can run alongside documentation work once T023 prerequisites exist; T024 follows T022/T023.

---

## Implementation Strategy

1. Build the format primitives and independent Python read-back tests first (T002–T003), then the F# walk/flat playback/parser/slice path (T004–T009).
2. Deliver **US1** as the conversion MVP: tests and CLI first, then fixture updates and acceptance (T010–T013).
3. Deliver **US2** against embedded fixtures to lock playback/editor parity before touching production assets (T014–T017).
4. Migrate the current cast once (T018–T020) and immediately remove the temporary migration and legacy code (T021). Old sidecar packs are then unsupported.
5. Verify direct-load and corruption guarantees (US4, T022–T024), update documentation and run the full validation guide (T025–T027).

No shader compilation, GPU capture or new dependency is required; the existing storage-buffer and shader contracts stay unchanged.

---

## Notes

- Conversion and runtime must both fail loudly with the asset id and offending table/field; a failed actor must not deny other actors.
- Do not add a geometry fingerprint, cross-file hash, raw authoring target table or retained sidecar fallback; these were explicitly rejected by the specification.
- Keep tests device-free where possible; the existing `assertAllocatesNothing` and 128-control overlap cases are mandatory regression checks.
- When a check needs unavailable external tooling (for example Blender), record the gap rather than claiming it passed, matching the project's validation convention.

---

## Phase 8: Convergence

- [X] T028 Extend v1 conversion validation in `tools/morphs_to_sugoi.py` to verify raw binary block coverage (no gaps, overlaps or trailing floats) and the applicable base-IQM table checks applied to v2 (`validate_tables`: declared filesize, mesh ranges and clip frame bounds) before packing, without rejecting valid morphless sources, and add covering tests in `tools/tests/test_morphs.py` per FR-009 / contracts/morph-conversion.md rule 1 (partial)
- [X] T029 Harden `ActorAsset.parseEmbeddedMorphs` in `world/ActorAsset.fs` to reject payload sections that overlap the 64-byte header or each other and non-zero geometry offset-table padding words, with matching F# and independent Python contract tests in `test/ActorTests.fs` and `tools/tests/test_embedded_iqm.py` per FR-007 / contracts/iqm-morph-extension.md failure rules (partial)
- [X] T030 Strengthen staged IQM verification in `tools/morphs_to_sugoi.py` (`find_extension_payloads` and `verify_staged_iqm`) to validate the written IQM's declared filesize, the appended node's 16-byte payload alignment and the payload structural layout before atomic replacement, with tests per FR-002 / SC-006 / contracts/morph-conversion.md rule 5 (partial)
- [X] T031 Enforce the contract's 16-byte `ofs_data` alignment in `Iqm.extensions` in `core/Iqm.fs` and add a `test/IqmTests.fs` case rejecting a 4-byte-aligned but non-16-byte-aligned extension payload per FR-002 / contracts/iqm-morph-extension.md (partial)
- [X] T032 Complete the T010 converter acceptance coverage in `tools/tests/test_morphs.py` for ordered v1 `--morphs`, v1 `--list-morphs` and `--automatic-only`, and the accepted 128-control boundary per FR-009 / SC-001 (partial)
