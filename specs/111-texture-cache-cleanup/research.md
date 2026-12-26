# Research: Stale texture cache cleanup

**Feature**: `111-texture-cache-cleanup` | **Date**: 2026-12-26

## D1 — Make cache entries self-describing

- **Decision**: Advance the cache entry header to format version 2 and record the canonical source
  path, lowercase-hex source revision, interpretation tag, source file size and source last-write
  UTC ticks alongside the existing dimensions/format/mip information. Bump the cache key
  `CodecVersion` to `bcnencoder-2.2.1/balanced/v2`. Version 1 entries have no attribution and are
  treated as unattributable stale entries and removed during cleanup.
- **Rationale**: The cache filename is a one-way hash of path + revision + interpretation + codec
  version, so a v1 entry cannot be matched back to a source file. Storing attribution in each v2
  file makes cleanup self-contained and lets a user-level shared cache stay safe across projects.
- **Alternatives considered**:
  - A sidecar index file: requires a second atomic file, locking across concurrent prepares, and
    rebuilding when the index is missing/corrupt; rejected for extra moving parts.
  - Reconstructing attribution from the hash by hashing all current assets: cannot identify entries
    for deleted assets at all; rejected.
  - Keeping v1 files indefinitely: they would be permanently unmanaged; rejected per clarification.

## D2 — Content verification fast path

- **Decision**: Store source size and last-write UTC ticks in the v2 header. During cleanup, if the
  source exists and both still match, retain the entry without reading the image. If either differs,
  compute the source content revision and retain only when it equals the recorded revision. If the
  source cannot be read, retain conservatively. A content edit that preserves both size and
  modification time is not detected by cleanup; it can never be served because cache lookup uses
  the current content revision.
- **Rationale**: Startup must stay bounded and synchronous before the project becomes usable;
  touching or rewriting a file often changes metadata, and hashing only on that mismatch preserves
  the "touch without content change retains cache" requirement without reading every asset every
  launch.
- **Alternatives considered**:
  - Always hash every cached source: exact, but startup reads all source bytes on every launch and
    can exceed SC-004 on large projects; rejected.
  - Metadata only, deleting on any mtime change: breaks the clarification/acceptance scenario that a
    timestamp-only touch retains its cache entry; rejected.
  - Always compare content by decoding the image: violates FR-011 (no decode/encode); hashing raw
    file bytes is sufficient.

## D3 — Cleanup timing and entry point

- **Decision**: Add `TextureCompression.pruneStaleCache` and expose a device-free
  `SharedState.loadAssets device audio root cacheDir` seam that calls cleanup synchronously and then
  `Assets.scan root device audio`. `SharedState.create` calls
  `loadAssets gpu.Device audio "assets" (TextureCompression.defaultCacheDir ())`; the active project
  asset tree is `Path.GetFullPath root`. Do not invoke cleanup from `Assets.scan` itself.
- **Rationale**: `SharedState.create` is the project-load path and runs before any asset work,
  matching the synchronous-before-usable clarification. A callable seam lets a headless test verify
  cleanup runs before scanning without a GPU; keeping cleanup out of `Assets.scan` avoids headless
  asset tests deleting entries in a developer's real user-level cache when they use temporary roots.
- **Alternatives considered**:
  - Cleanup inside `Assets.scan`: every headless fixture that calls `scan` would run against the
    real/default cache unless every caller supplied a cache override; rejected.
  - Directly in `SharedState.create` with no seam: untestable without a GPU/device; rejected.
  - Background cleanup after startup: contradict the clarified synchronous timing and adds
    coordination with active texture preparation; rejected.
  - A settings UI or explicit command only: does not satisfy automatic cleanup on load; rejected.

## D4 — Cleanup decision rules and scope

- **Decision**: For each cache-directory file:
  - Ignore unrelated filenames.
  - Temporary files matching `.texcache.tmp-` are skipped while their mtime is within 1 hour; older
    ones are removed as abandoned.
  - Any `.texcache` entry whose header cannot be parsed/validated, has an unsupported version
    (including v1), or has missing/malformed attribution is removed as stale.
  - If the recorded source path is outside the canonical active project root, retain the entry.
  - If the recorded source path is under the active root:
    - source missing: remove;
    - source present with matching size and mtime ticks: retain;
    - source present with differing metadata: hash; matching revision retains, differing revision
      removes; an unreadable source retains conservatively.
  - No deletion is based on total cache size, entry count or entry age (beyond the temporary-file
    age rule, which applies only to incomplete temp files, never completed entries).
  - Completed final entries are never rewritten in place; atomic rename exposes only complete files.
    A deletion blocked by another process holding the file is reported and retained; cleanup runs
    before this process's texture preparation, and young temp files protect in-progress writes.
- **Rationale**: Matches all four clarifications and FR-002 through FR-012, keeps cleanup
  independent of asset-manifest parsing, and protects other projects/unmounted paths and concurrent
  readers.
- **Alternatives considered**:
  - Scanning manifests/models for unreferenced images: explicitly out of scope per clarification/
    spec; would add parsing cost and risk faults.
  - Global deletion of entries whose paths are missing regardless of project root: could delete
    caches for another project or an unmounted drive; rejected by FR-005.
  - Cross-process cache locking: adds a lock protocol and failure modes for a startup-only cleanup;
    atomic rename + young temp files + reported blocked deletion are sufficient.

## D5 — Header layout and cleanup performance

- **Decision**: Use a self-describing little-endian v2 header
  (`magic`, format version, format code, interpretation code, reserved, dimensions, mip/level
  counts, source size, source last-write ticks, path length, UTF-8 source path, 64-byte lowercase
  hex revision, level length table). Cleanup reads only the fixed prefix, source path/revision and
  level length table, validates exact file length against the table, and never reads block payloads.
  `tryReadCache` validates the same complete header before reading levels.
- **Rationale**: Cleanup cost is proportional to entries and header metadata, not texture data;
  this supports SC-004 and avoids decoding/encoding or reading gigabytes of cached blocks.
- **Alternatives considered**:
  - Reading the full cache file to validate before deleting: needlessly expensive; header length +
    file-length consistency is enough to identify corrupt/truncated entries without loading blocks.
  - Storing attribution only in the filename: cannot store canonical path/metadata reversibly and
    would couple cleanup to naming rules.

## D6 — Cache write/read changes

- **Decision**: `storeCache` keeps the existing atomic temp-file + rename protocol, stamps the v2
  header and captures the source file's current size and last-write UTC ticks (zero if the source
  is unavailable during direct test calls). `tryReadCache` accepts only v2 headers and validates
  magic/version/format/interpretation/dimensions/levels/path/revision/lengths/exact file size.
  `storeCache` still caches only compressed payloads; raw/uncompressed exceptions remain uncached.
- **Rationale**: Preserves the existing cache semantics and atomicity while adding the attribution
  needed for cleanup. Version 2 key/header separation avoids mixing old entries with new metadata.
- **Alternatives considered**:
  - Mutating v1 headers in place: old headers have no space/fields for attribution; rejected.
  - Changing the cache key formula beyond the codec/version bump: unnecessary; existing key already
    includes path, revision and interpretation.

## D7 — Reporting and failure handling

- **Decision**: `pruneStaleCache` returns a `CleanupReport` containing `RemovedEntries` and
  `RemovedBytes`, counting every cache file actually removed (stale `.texcache` entries and
  abandoned temp files). `SharedState.loadAssets` prints one summary line on every cleanup pass,
  including zero: `texture cache cleanup: removed <N> entries (<B> bytes)`. Cleanup I/O/delete errors
  are reported through the existing `Diagnostics.reportf` surface, never thrown to fail project load;
  individual failed deletions are not counted as removed. Corrupt/missing cache directories return
  zero.
- **Rationale**: Satisfies FR-008/FR-010 and SC-005/SC-006 including zero-reclaim reporting, without
  turning a successful cleanup into a GUI error tally entry. The returned report also makes
  idempotence directly testable.
- **Alternatives considered**:
  - Logging only non-zero removals: leaves zero-reclaim reporting to the return value and conflicts
    with the clarified log-surface requirement; rejected.
  - Reporting success through `Diagnostics.reportf`: that surface is the non-fatal error tally;
    normal cleanup success is not an error; rejected.
  - Failing startup on a cleanup error: violates FR-008 (cleanup must not prevent project load).

## D8 — Test strategy

- **Decision**: Add `test/TextureCacheCleanupTests.fs` using temporary project roots and cache
  directories: v2 header round-trip/metadata, missing source removal, current entry retention (fast
  path), touched-content retention (hash equality), changed revision removal, multiple
  interpretations, outside-project/unreadable preservation, corrupt/v1 removal, temp-file handling,
  idempotence, reporting bytes/entries, scope root matching, and a device-free
  `SharedState.loadAssets` test proving cleanup runs before `Assets.scan`. Include the 1,000-entry
  metadata performance assertion (under 5 seconds, no decode/encode). Update existing
  `TextureCompressionTests.fs` only where its helper expectations touch the cache header/key
  version.
- **Rationale**: All cleanup decisions are device-free and deterministic; temp directories avoid
  touching the developer cache; existing cache tests continue to exercise prepare/store/read.
- **Alternatives considered**:
  - Manual-only validation: not repeatable; rejected by the project's headless-test convention.
  - Testing by running the full GPU app on the real cache: destructive and device-dependent;
    rejected for automated coverage (quickstart keeps an optional manual check).
