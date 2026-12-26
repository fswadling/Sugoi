# Tasks: Stale texture cache cleanup

**Input**: Design documents from `/specs/111-texture-cache-cleanup/`

**Prerequisites**: plan.md (required), spec.md (required for user stories), research.md, data-model.md, contracts/texture-cache.md, quickstart.md

**Tests**: Included — the spec defines independent headless verification and the plan adds `test/TextureCacheCleanupTests.fs`.

**Organization**: Tasks are grouped by user story to enable independent implementation and testing of each story.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies)
- **[Story]**: Which user story this task belongs to (e.g., US1, US2)
- Include exact file paths in descriptions

## Path Conventions

- Single project layout at repository root: `core/`, `state/`, `test/`.
- `core/TextureCompression.fs` is the existing cache owner; `state/SharedState.fs` is the project-load entry point; `test/TextureCacheCleanupTests.fs` is the new headless test module.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Confirm the existing project setup needs no new dependencies or configuration.

- [X] T001 Confirm `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` build as-is and require no new package references; record the baseline build/test result before adding cache format v2.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Cache v2 attribution is required by every cleanup rule.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [X] T002 Add `CacheEntryAttribution`, `CleanupReport`, v2 header constants/offsets and the `CodecVersion = "bcnencoder-2.2.1/balanced/v2"` bump to `core/TextureCompression.fs`, matching `data-model.md` and `contracts/texture-cache.md`.
- [X] T003 Implement v2 header generation and validation in `storeCache`/`tryReadCache` in `core/TextureCompression.fs`: include canonical source path, revision, interpretation, source size and last-write UTC ticks (zero when unavailable), validate exact header/payload size and level lengths, reject v1/unsupported headers as misses, and preserve the atomic temp-file + rename write protocol (depends T002).
- [X] T004 Update existing cache tests in `test/TextureCompressionTests.fs` for v2 key/header expectations; leave detailed attribution/truncation coverage to the new cleanup test module, and confirm existing `storeCache`/`tryReadCache` tests pass (depends T003).

**Checkpoint**: Foundation ready — cache entries carry source attribution and v2 reads/writes are validated.

---

## Phase 3: User Story 1 - Reclaim disk space from deleted assets automatically (Priority: P1) 🎯 MVP

**Goal**: On project load, synchronously remove cache entries for deleted source images, superseded source revisions, and unattributable/corrupt entries while retaining current valid entries and reporting reclaimed counts/bytes.

**Independent Test**: Create a temporary project root and v2 cache containing current, deleted-source, changed-source, corrupt/v1 and out-of-scope entries; call `TextureCompression.pruneStaleCache` and verify the expected entries are removed/retained and the returned report matches actual removals/bytes.

### Tests for User Story 1

- [X] T005 [US1] Create `test/TextureCacheCleanupTests.fs` with temporary project-root/cache helpers and US1 cases: v2 attribution round-trip, deleted-source removal and report counts, current-source fast-path retention, touched-source retention, changed-content revision removal, multiple interpretations, v1 removal, and a device-free `SharedState.loadAssets` test proving cleanup runs before `Assets.scan`; register the module in `test/Sugoi.Tests.fsproj` (depends T003).

### Implementation for User Story 1

- [X] T006 [US1] Implement the core stale decision logic in `TextureCompression.pruneStaleCache (projectRoot: string) (cacheDir: string) : CleanupReport` in `core/TextureCompression.fs`: canonicalize the active root and scope entries, read header attribution without payload, remove missing-source and superseded-revision entries using the size/mtime fast path plus content-revision comparison, remove v1/corrupt/unattributable entries, preserve out-of-scope/unreadable entries, and count actual removed entries/bytes; leave temp-file/error/no-cap hardening to T010 (depends T002, T003).
- [X] T007 [US1] Expose a device-free `SharedState.loadAssets device audio root cacheDir` seam in `state/SharedState.fs` that calls `TextureCompression.pruneStaleCache root cacheDir` synchronously before `Assets.scan root device audio`, have `SharedState.create` call it with `"assets"` and `defaultCacheDir()`, print `texture cache cleanup: removed <N> entries (<B> bytes)` on every pass including zero, and ensure cleanup failures stay diagnostics-only and never prevent project load (depends T006).
- [X] T008 [US1] Run the US1 tests in `test/TextureCacheCleanupTests.fs` and existing cache tests in `test/TextureCompressionTests.fs`, including the `SharedState.loadAssets` startup-wiring test; fix failures until green (depends T005, T007).

**Checkpoint**: User Story 1 is fully functional and independently testable — deleted/stale entries are reclaimed on project load with accurate reporting.

---

## Phase 4: User Story 2 - Cleanup is safe, bounded work with no arbitrary cap (Priority: P2)

**Goal**: Make cleanup resilient to missing/corrupt files, temporary writes, I/O errors, repeated passes, and arbitrarily large valid caches without deleting valid entries by size/age.

**Independent Test**: Run cleanup against missing/empty/corrupt cache directories, young and old temporary files, an unreachable/unreadable path, a large set of valid entries, and a second no-change pass; verify safety, zero-cap preservation and idempotent zero reporting.

### Tests for User Story 2

- [X] T009 [US2] Extend `test/TextureCacheCleanupTests.fs` with US2 cases: missing/empty cache directory, corrupt/truncated entries, outside-root/unreadable preservation, young vs abandoned temporary `.texcache.tmp-*` files, a large valid cache with no eligible entries, delete/enumeration error tolerance, second-pass idempotence with `{0, 0}` report, and a 1,000-entry metadata check asserting under 5 seconds and no texture decode/encode (depends T005).

### Implementation for User Story 2

- [X] T010 [US2] Harden `TextureCompression.pruneStaleCache` in `core/TextureCompression.fs`: ignore temporary files younger than 1 hour and remove older abandoned ones; catch/delete/read/enumeration errors and blocked deletions through `Diagnostics.reportf` without aborting load or corrupting concurrent readers; preserve valid entries regardless of total size/count/age; and keep cleanup idempotent (depends T006).
- [X] T011 [US2] Run the US2 tests in `test/TextureCacheCleanupTests.fs`, including the 1,000-entry performance assertion and concurrent temp-file safety; verify no source asset is modified and fix failures until green (depends T009, T010).

**Checkpoint**: User Story 2 is safe, bounded, observable and idempotent with no arbitrary cache cap.

---

## Phase 5: Polish & Cross-Cutting Concerns

**Purpose**: Validate the complete feature against spec, contracts and quickstart; confirm no unrelated behavior changed.

- [X] T012 Run the quickstart headless validation and full build/test suite (`dotnet build Sugoi.fsproj`, `dotnet build test/Sugoi.Tests.fsproj`, `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj`), verify `specs/111-texture-cache-cleanup/contracts/texture-cache.md` and `data-model.md` compliance, and record any known pre-existing unrelated test failures.
- [X] T013 Review `core/TextureCompression.fs`, `state/SharedState.fs`, `test/TextureCacheCleanupTests.fs`, `test/TextureCompressionTests.fs` and `test/Sugoi.Tests.fsproj` for dead code, per-frame work, no-size-cap compliance, hot-asset scope creep, and unintended source-asset changes.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: No dependencies — can start immediately.
- **Foundational (Phase 2)**: Depends on Setup; blocks all user stories.
- **User Story 1 (Phase 3)**: Depends on Foundational (T002–T004).
- **User Story 2 (Phase 4)**: Depends on US1 implementation (T006) and shares `test/TextureCacheCleanupTests.fs` with T005; run after US1.
- **Polish (Phase 5)**: Depends on both user stories.

### User Story Dependencies

- **US1 (P1)**: Foundation-only dependency; delivers the MVP (sync cleanup on load).
- **US2 (P2)**: Integrates with US1's `pruneStaleCache` and test module; hardens safety, temp-file handling and no-cap/idempotence behavior.

### Parallel Opportunities

- No meaningful `[P]` task split in this feature: implementation is concentrated in `core/TextureCompression.fs`, and all new tests live in one module `test/TextureCacheCleanupTests.fs`. Keep tasks sequential to avoid conflicting edits.
- Verification commands in T008/T011/T012 can be re-run independently after their prerequisite task completes.

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1 setup check.
2. Complete Phase 2 cache v2 attribution/read/write.
3. Complete Phase 3 US1 cleanup, SharedState wiring and US1 tests.
4. **STOP and VALIDATE**: Deleted-source and changed-revision entries are removed synchronously before project usability, with current entries retained and report counts accurate.

### Incremental Delivery

1. Foundation (v2 cache attribution) → cache round-trip tests pass.
2. US1 → deleted/superseded/unattributable cleanup works on load.
3. US2 → temp-file/error/idempotence/no-cap hardening and resilience tests pass.
4. Polish → full build/test and quickstart/contract review.

### Parallel Team Strategy

Single-file core and single new test module make parallel coding counterproductive; one implementer should run T002→T013 in order. Independent reading/review of `contracts/texture-cache.md` and `quickstart.md` can happen alongside implementation.

---

## Notes

- Tests are included as the primary headless validation channel for this device-free feature; run them with `DOTNET_ROLL_FORWARD=Major` if the host lacks the .NET 10 runtime.
- Cleanup runs synchronously before `Assets.scan`; do not invoke it from `Assets.scan` fixtures because tests use temporary project roots against the user cache directory.
- No cache size/count/age cap: only missing sources, superseded revisions, unattributable/corrupt entries and abandoned temporary files are removal candidates.
- Do not add hot asset add/remove/reload behavior — explicitly out of scope.
