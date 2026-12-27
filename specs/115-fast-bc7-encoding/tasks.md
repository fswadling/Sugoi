# Tasks: Fast first-load BC7 texture preparation

**Input**: Design documents from `/specs/115-fast-bc7-encoding/`

**Prerequisites**: plan.md, spec.md, research.md, data-model.md, contracts/native-codec.md, quickstart.md

**Tests**: Included because the spec's acceptance criteria require measurable verification
(fidelity, determinism, cache invalidation, error paths, shared CPU budget) and the plan calls for
headless tests.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: User story label (US1, US2, US3, US4)
- Include exact file paths in descriptions

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Add the vendored codec source, native documentation and capture the pre-change baseline before the old codec is removed.

- [X] T001 Vendor the pinned `bc7enc` sources into `native/bc7enc/`: copy `bc7enc.c`, `bc7enc.h`, `bc7decomp.cpp`, `bc7decomp.h`, `rgbcx.h`, `rgbcx_table4.h` and `LICENSE` from upstream commit `f66c2e489b07138f2673a2fb3d27c1aa1d565c48`; add `native/bc7enc/README.md` recording the upstream URL, commit, license and used files.
- [X] T002 [P] Add `libtexcodec.so` to `native/.gitignore`.
- [X] T003 [P] Update `native/README.md` to document the `libtexcodec.so` build product, vendored codec provenance/license and that it contains the shared compression worker pool.
- [X] T004 [P] Capture the pre-change baseline in `specs/115-fast-bc7-encoding/baseline.md` using the named reference set and scripts in `specs/115-fast-bc7-encoding/quickstart.md`: cold timings for the five reference textures (including the 4096×2048 `SummerCity.png` panorama), the `SchoolPool` environment, a bypass path and a cache-hit run; decoded level-0 RGB PSNR and max alpha error for each reference texture; and existing fidelity test results. This MUST run before T007/T009 remove `BCnEncoder.Net`.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Native codec library, F# seam and build/copy wiring that every user story needs.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete. T007/T009 MUST NOT start before T004 has recorded the baseline.

- [X] T005 Implement `native/texture_codec.cpp` per `specs/115-fast-bc7-encoding/contracts/native-codec.md`: export `sugoi_bc7_encode`, `sugoi_bc5_encode`, `sugoi_bc7_decode`, `sugoi_bc5_decode` plus the diagnostics getters `sugoi_codec_worker_count` and `sugoi_codec_peak_active_workers`; validate arguments and return status codes; initialise `bc7enc_compress_block_init()` and `rgbcx::init()` via `std::call_once`; implement the lazily-created global worker pool capped at `max(1, hardware_concurrency())` with deterministic row-chunk block encoding and the per-call `threads` cap; track peak active encode jobs with an atomic high-water mark; encode BC7 with uber0/parts64/linear weights and BC5 with `rgbcx::encode_bc5(..., 0, 1, 4)`; decode BC7 with `bc7decomp::unpack_bc7` and BC5 with `rgbcx::unpack_bc5` (B=0, A=255), cropping padded blocks to logical width/height.
- [X] T006 Update `native/build.sh` to compile `native/bc7enc/bc7enc.c` as C and `native/texture_codec.cpp` + `native/bc7enc/bc7decomp.cpp` as C++17 with `-pthread`, linking `native/libtexcodec.so`; use portable baseline flags (`-O3`, no `-march=native`/machine-specific flags); keep the existing `libcimgui.so` build unchanged.
- [X] T007 [P] Update `Sugoi.fsproj`: remove the `BCnEncoder.Net` package reference and add a `CopyTextureCodec` target copying `native/libtexcodec.so` to `$(OutDir)` (matching `CopyImGuiBackend`).
- [X] T008 [P] Update `test/Sugoi.Tests.fsproj`: add a `CopyTextureCodec` target copying `../native/libtexcodec.so` to `$(OutDir)`.
- [X] T009 Update `core/TextureCompression.fs` to call the native codec: remove `BCnEncoder.Encoder`/`Decoder`/`Shared` opens and types, declare `[<DllImport("texcodec", CallingConvention = CallingConvention.Cdecl)>]` entry points, implement `encodeCompressed`/`decodeLevel` through them with existing padded dimensions, byte-size expectations, argument validation and non-zero-status `failwithf` checks; leave selection, `mipChain`, `padToBlocks`, byte math, cache key/store logic and `TextureFormat`/`PreparedTexture` types unchanged; bump `CodecVersion` to `bc7enc-f66c2e4/uber0-p64/rgbcx-bc5/v3`.

**Checkpoint**: `./native/build.sh && dotnet build` succeeds; `BCnEncoder.Net` is no longer referenced by `Sugoi.fsproj`; `baseline.md` exists.

---

## Phase 3: User Story 1 - Enter a newly loaded location without waiting minutes (Priority: P1) 🎯 MVP

**Goal**: First-time preparation of new/changed textures completes in seconds, using the shared CPU budget, with no block encoding on the render thread and no regression in unaffected paths.

**Independent Test**: Build the native library and app, then run the cold-cache timing and environment procedures in `specs/115-fast-bc7-encoding/quickstart.md` on the named reference set (including the 4096×2048 panorama and SchoolPool environment): preparation is ≤2 s on the reference 12-core desktop and ≥10× faster than the recorded baseline; cache hits on the second run do no encode; BC5/bypass/cache-hit stay within 5%; concurrent preparation never exceeds the shared worker budget.

### Implementation/Validation for User Story 1

- [X] T010 [US1] Build and run the existing texture tests end-to-end after the codec swap (`./native/build.sh`, `dotnet build`, `dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~TextureCompression|FullyQualifiedName~TextureFidelity"`); fix any integration issues in `native/texture_codec.cpp`, `core/TextureCompression.fs`, or the `.fsproj` copy targets.
- [X] T011 [US1] Run the cold-cache performance procedure in `specs/115-fast-bc7-encoding/quickstart.md` for the five named reference textures (including `SummerCity.png` 4096×2048 and its full mip chain) and the `SchoolPool` environment; compare against `specs/115-fast-bc7-encoding/baseline.md` and confirm SC-001 (≤2 s, ≥10×, environment wall time ≥90% lower, cache hit no re-encode); confirm no encode path runs on the render thread (`render/Texture.fs`, `world/AssetLoad.fs`, `world/Assets.fs` unchanged in that respect).
- [X] T012 [US1] Verify the shared CPU budget under simultaneous preparations: add a headless test/check (in `test/TextureCompressionTests.fs` or a validation script) that runs concurrent `preparePixels`/native encodes and asserts `sugoi_codec_peak_active_workers() <= sugoi_codec_worker_count()` while outputs stay deterministic; confirm `sugoi_codec_worker_count() >= 1` and the single-preparation path can use the pool; record results.
- [X] T013 [US1] Measure BC5, bypass and cache-hit paths against `specs/115-fast-bc7-encoding/baseline.md` using the quickstart procedure and confirm SC-005/FR-010 (each within 5% of baseline; BC5 should improve); record the comparison.

**Checkpoint**: User Story 1 is validated with measured timings, unaffected-path checks and shared-budget verification.

---

## Phase 4: User Story 2 - Trust the prepared artwork (Priority: P1)

**Goal**: Colour, alpha cutouts, normals and lighting remain within the existing fidelity guarantees, the agreed 1-LSB alpha tolerance and the pre-change PSNR baseline.

**Independent Test**: Run the fidelity, NPOT decode and alpha tests; compare post-change PSNR/alpha for the named reference set against `baseline.md`; compare matched views of reference colour/cutout/normal assets.

### Tests for User Story 2

- [X] T014 [P] [US2] Add NPOT decode-cropping and BC5 decode-fill tests to `test/TextureCompressionTests.fs` (e.g. 3×7, 1×1: exact `width*height*4` output, edge pixels preserved; BC5 decode has R/G populated, B=0, A=255 per `contracts/native-codec.md`).
- [X] T015 [P] [US2] Add an opaque/constant-alpha decode test to `test/TextureFidelityTests.fs` confirming every opaque texel remains ≥ the opacity threshold and decoded channel error stays ≤1 LSB, alongside the existing BC7 cutout and BC5 normal-direction assertions.

### Implementation/Validation for User Story 2

- [X] T016 [US2] Run `dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~TextureFidelity|FullyQualifiedName~TextureCompression"` and run the quickstart quality script on the named reference set; compare decoded RGB PSNR/alpha against `specs/115-fast-bc7-encoding/baseline.md` and confirm SC-002 (PSNR within 0.5 dB, alpha ≤1 LSB, cutout ≤1%, normals ≥95% within five degrees); record results.

**Checkpoint**: Fidelity, decode and reference-set PSNR contracts verified against the pre-change baseline.

---

## Phase 5: User Story 3 - Upgrade without stale or inconsistent results (Priority: P2)

**Goal**: Old-encoder cache entries miss and regenerate once; identical sources produce byte-identical payloads regardless of thread count/scheduling; cache corruption behaviour is unchanged.

**Independent Test**: Seed an old-`CodecVersion` cache entry and verify miss/regeneration; encode the same source with 1 vs all threads and concurrently, comparing bytes; run existing cache cleanup/round-trip tests.

### Tests for User Story 3

- [X] T017 [US3] Add determinism tests to `test/TextureCompressionTests.fs`: encode the same input with `threads=1` and `threads=0` (all pool workers) via the native `texcodec` entry point and assert byte-identical output; run repeated and concurrent `preparePixels` calls on the same key and assert byte-identical compressed payloads.
- [X] T018 [US3] Add an old-`CodecVersion` cache-invalidation test to `test/TextureCompressionTests.fs`: construct a valid v2 cache entry under the legacy key by computing the legacy SHA-256 filename from `canonicalPath\0revision\0display\0bcnencoder-2.2.1/balanced/v2` (or an equivalent fixture helper), assert `tryReadCache` misses under the new `CodecVersion`, then prepare/store and assert the new-version entry exists and reads back; keep existing corrupt/truncated/temp tests running.
- [X] T019 [US3] Run `dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~TextureCompression|FullyQualifiedName~TextureCacheCleanup|FullyQualifiedName~TextureResidency|FullyQualifiedName~PanoramicSkydome"` and confirm determinism, cache-version, corruption and cleanup tests pass.

**Checkpoint**: Determinism and cache upgrade contract verified.

---

## Phase 6: User Story 4 - Keep failures actionable and targets supported (Priority: P3)

**Goal**: Invalid/failed preparation remains loud and recoverable; the Linux x64 target builds and the GPU capability gate is untouched.

**Independent Test**: Exercise native argument errors and full build/test on Linux x64; confirm diagnostics and retry paths still work and the app runs with the native library copied.

### Tests for User Story 4

- [X] T020 [US4] Add a native error-path test to `test/TextureCompressionTests.fs` exercising invalid dimensions/threads on the `texcodec` entry points and confirming non-zero status (and that the F# wrapper rejects invalid inputs rather than returning default/partial results).
- [X] T021 [US4] Run the full headless suite `dotnet test test/Sugoi.Tests.fsproj` on Linux x64 and confirm all tests pass, including existing failure/retry paths, and that `libtexcodec.so` is present in both app and test output directories after build.

**Checkpoint**: Error handling, packaging and the full headless suite verified.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, cleanup and final validation.

- [X] T022 [P] Update `README.md` requirements/build/troubleshooting sections to mention that `./native/build.sh` builds `native/libtexcodec.so` (needed for texture preparation) and add a troubleshooting row for `DllNotFoundException: texcodec`.
- [X] T023 [P] Remove any leftover `BCnEncoder` references/comments or unused imports in `core/TextureCompression.fs`, `Sugoi.fsproj`, and test/docs; verify the package is absent from the build output/dependency files.
- [X] T024 Run final validation per `specs/115-fast-bc7-encoding/quickstart.md`: clean build, headless tests, cold timing and quality comparison against `baseline.md` (SC-001/SC-002/SC-005, including the 4096×2048 panorama and SchoolPool environment), cache-upgrade scenario (SC-003), shared-budget check and visual spot check; record results.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: starts immediately. T004 baseline capture MUST complete before T007/T009 remove `BCnEncoder.Net`; T004 can run in parallel with T001–T003.
- **Foundational (Phase 2)**: depends on Setup. T006 depends on T001/T005; T007/T008 depend on T006; T009 depends on T005/T006 (and T004 for baseline ordering).
- **User Stories (Phase 3–6)**: all start after Foundational. Priority order: US1 → US2 → US3 → US4.
- **Polish (Phase 7)**: depends on all stories; T022/T023 can start once T007/T009 exist.

### User Story Dependencies

- **US1 (P1)**: needs Foundational; validates performance, unaffected paths and shared budget.
- **US2 (P1)**: needs Foundational; independent of US1 except shared build; T016 compares against T004 baseline.
- **US3 (P2)**: needs Foundational; independent of US1/US2 except shared `test/TextureCompressionTests.fs` edits (sequence after T014).
- **US4 (P3)**: needs Foundational; independent of others except shared `test/TextureCompressionTests.fs` edits (sequence after T018).

### Within Each User Story

- Tests are written before validation tasks and must pass before the story checkpoint.
- Shared test file edits (`test/TextureCompressionTests.fs`) are ordered T012 → T014 → T017 → T018 → T020 to avoid conflicts; `test/TextureFidelityTests.fs` T015 can run parallel with T014.
- Baseline T004 must precede T007/T009 and any post-change comparison (T011/T013/T016/T024).

### Parallel Opportunities

- Setup: T002, T003 and T004 in parallel.
- Foundational: T007 and T008 in parallel after T006.
- US2: T014 and T015 in parallel (different test files).
- Polish: T022 and T023 in parallel.
- User stories can be split across developers after Foundational, keeping shared-file edits sequential as noted.

---

## Parallel Example: User Story 2

```bash
Task: "Add NPOT decode-cropping and BC5 decode-fill tests to test/TextureCompressionTests.fs (T014)"
Task: "Add opaque/constant-alpha decode test to test/TextureFidelityTests.fs (T015)"
```

---

## Implementation Strategy

### MVP First (User Story 1)

1. Complete Phase 1: Setup, including T004 baseline capture before codec removal.
2. Complete Phase 2: Foundational (native codec, build wiring, F# seam).
3. Complete Phase 3: US1 (integration check, cold timing/environment measurement, shared-budget and unaffected-path checks) and validate the ≤2 s / ≥10× target.

### Incremental Delivery

1. Setup + Foundational → codec swapped and builds.
2. US1 → verify performance, shared budget and no-regression targets.
3. US2 → verify fidelity, decode and reference-set PSNR against baseline.
4. US3 → verify determinism and cache-version invalidation.
5. US4 → verify error paths, full headless suite and packaging.
6. Polish → docs, cleanup and final quickstart validation.

---

## Notes

- `BCnEncoder.Net` must not remain anywhere in the app's project file after T007; tests must compile without it after T009.
- Native `libtexcodec.so` is built by `native/build.sh`; both app and test output directories need the copy targets for headless tests to resolve `DllImport("texcodec")`.
- Do not add timing assertions to xUnit; performance is validated by the quickstart procedure and `baseline.md`.
- Preserve existing public signatures used by tests (`encodeCompressed`, `decodeLevel`, `preparePixels`, cache functions, `CodecVersion` symbol).

---

## Phase 8: Convergence

- [X] T025 Run the `specs/115-fast-bc7-encoding/quickstart.md` visual/fidelity spot check on a display-capable machine (matched far/near views of the cutout actor, colour prop and normal-mapped surface against pre-change outputs) and record the results in `specs/115-fast-bc7-encoding/verification.md` per US2/SC-002 (partial)
- [X] T026 Repeat cold-cache timing and quality measurements for the reference set, the SchoolPool environment, BC5, bypass and cache-hit paths and report medians over repeated runs in `specs/115-fast-bc7-encoding/baseline.md` and `verification.md` per Spec Assumptions (measurement method) (partial)

---

## Phase 9: Convergence

- [X] T027 Complete the remaining in-game matched far/near visual spot check from T025 on an unlocked display (cutout actor, colour prop and normal-mapped surface against pre-change outputs), record the results in `specs/115-fast-bc7-encoding/verification.md`, and close T025 per US2/SC-002 (partial)
