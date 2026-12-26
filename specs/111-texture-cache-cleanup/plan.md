# Implementation Plan: Stale texture cache cleanup

**Branch**: `111-texture-cache-cleanup` | **Date**: 2026-12-26 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/111-texture-cache-cleanup/spec.md`

## Summary

Add source attribution to each derived texture cache entry and run a synchronous, lifecycle-based
cache cleanup during project load before any asset or texture work begins. Cleanup removes entries
for source images deleted from the active project tree, entries for superseded source content
revisions, corrupt/truncated/unattributable entries (including the existing v1 cache), and
abandoned temporary files. It preserves entries for current sources, other projects, unavailable
external locations, and unreadable sources, with no size/count/age cap. Verification uses the
stored source size and modification time as a fast path and hashes source content only when either
differs.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: Existing project dependencies only (`BCnEncoder.Net` 2.2.1,
`System.IO`, `System.Security.Cryptography`); no new NuGet packages.

**Storage**: Existing content-addressed derived texture cache on disk (`FFS_TEXTURE_CACHE` or
`<LocalApplicationData>/Sugoi/texture-cache`); cache entry header advances to format version 2 with
source attribution; cache key `CodecVersion` advances to `bcnencoder-2.2.1/balanced/v2`.

**Testing**: xUnit 2.9.2 headless tests using temporary project/cache directories; no GPU device
module required.

**Target Platform**: Desktop Windows/Linux/macOS; cleanup is device-free and runs on the existing
project-load path before `Assets.scan` creates the texture loader or worker pool.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: SC-004 — pruning 1,000 cache entries performs no texture decode/encode and
completes within 5 seconds on the reference desktop; cleanup reads only cache headers/metadata,
not payload blocks; source content is hashed only when source metadata differs.

**Constraints**: Synchronous before project usability; no maximum cache size/count/age policy;
only missing/superseded/unattributable entries are eligible; cleanup failures are reported and
never fail project load; no hot asset add/remove/reload; source assets are never modified.

**Scale/Scope**: Projects can grow without a fixed cache budget; shipped assets (~281 textures)
and larger projects produce hundreds to thousands of cache entries; cleanup work is linear in
cache entries, with content hashing proportional to sources whose size/mtime changed or are
missing metadata.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Extends `core/TextureCompression.fs` (existing cache owner) and adds one call site in `state/SharedState.fs`; no new subsystem, UI, or background framework. |
| II. Fail Loudly | PASS | Corrupt/unattributable entries are deleted as stale; cleanup I/O errors are reported through diagnostics and never fail project load; unreadable sources are conservatively retained; stale content is never served. |
| III. Spec-First | PASS | Derived from `specs/111-texture-cache-cleanup/spec.md` and its four 2026-12-26 clarifications. |
| IV. Data-Oriented Architecture | PASS | Small attribution/report records and an explicit binary header; cleanup operates on existing cache files with ordinary structs/records; no object graph. |
| V. Minimise GC Pressure | PASS | Cleanup is a cold, once-per-load pass; no GPU work, no per-frame allocation, metadata fast path avoids reading source content in the common case. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design keeps the work inside existing cache/load modules and
adds no runtime hot-path or fallback machinery.

## Project Structure

### Documentation (this feature)

```text
specs/111-texture-cache-cleanup/
├── spec.md              # Feature specification
├── plan.md              # This file
├── research.md          # Phase 0 decisions
├── data-model.md        # Phase 1 entities and validation rules
├── contracts/
│   └── texture-cache.md # Cache v2 header, attribution and cleanup contract
└── quickstart.md        # Headless and manual validation
```

### Source Code (repository root)

```text
core/
└── TextureCompression.fs    # Cache header v2 attribution, read/write validation, source metadata,
                             #   pruneStaleCache and CleanupReport; bump CodecVersion
state/
└── SharedState.fs           # Device-free `loadAssets` seam: cleanup synchronously before Assets.scan;
                             #   log cleanup summary on every pass
test/
├── TextureCacheCleanupTests.fs  # NEW: temp-project/cache cleanup scenarios + header round-trip
├── TextureCompressionTests.fs   # Keep existing cache tests green against v2 (adjust if needed)
└── Sugoi.Tests.fsproj           # Register TextureCacheCleanupTests
```

**Structure Decision**: Keep the existing flat domain-cluster layout. `core/TextureCompression.fs`
already owns cache key derivation, header serialisation/validation, source revision hashing and the
cache directory; the new attribution fields and cleanup function belong there. `state/SharedState.fs`
exposes a device-free `loadAssets device audio root cacheDir` seam that calls cleanup before
`Assets.scan`; `create` uses it for the real project root. This makes cleanup explicit and testable,
and leaves `Assets.scan`/headless asset fixtures free to use temporary roots without touching the
user's real cache. No new top-level directory or project is introduced.

## Complexity Tracking

No Constitution Check violations to justify.
