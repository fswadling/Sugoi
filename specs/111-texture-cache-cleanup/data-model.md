# Data Model: Stale texture cache cleanup

**Feature**: `111-texture-cache-cleanup` | **Date**: 2026-12-26

## Cache header v2 attribution

A cache entry on disk is one compressed texture representation for one source path, source content
revision and interpretation. The v2 header carries:

```fsharp
type CacheEntryAttribution =
    { SourcePath : string                  // canonical absolute source image path (UTF-8 in header)
      SourceRevision : string              // lowercase hex SHA-256 of source file content
      Interpretation : TextureInterpretation
      SourceSize : int64                   // source file length in bytes; 0 when unavailable at write
      SourceLastWriteUtcTicks : int64 }    // source UTC write ticks; 0 when unavailable at write
```

The header also retains the existing representational fields: format code (`Bc7Srgb`,
`Bc7Linear`, `Bc5Linear`), width, height, mip level count, level count and per-level byte lengths.
See [contracts/texture-cache.md](./contracts/texture-cache.md) for the byte layout and validation
rules.

Validation rules:
- `SourcePath` is non-empty, valid UTF-8, canonical absolute, and bounded in length.
- `SourceRevision` is exactly 64 lowercase hex characters (SHA-256).
- `Interpretation` is a cached interpretation (`Display`, `Numeric`, `Normal`) and agrees with the
  format code (`Bc7Srgb` ↔ Display, `Bc7Linear` ↔ Numeric, `Bc5Linear` ↔ Normal).
- `Width`/`Height` are positive; `MipLevels` equals `floor(log2(max(Width, Height))) + 1`; `LevelCount`
  equals `MipLevels`.
- Every level length equals `ceil(lw/4) * ceil(lh/4) * 16`; header length plus sum of level lengths
  equals the exact file length.
- Any failure makes the entry unattributable/corrupt → cleanup removes it; `tryReadCache` treats it as
  a cache miss.

## Cleanup report

```fsharp
[<Struct>]
type CleanupReport =
    { RemovedEntries : int
      RemovedBytes : int64 }
```

- One report per cleanup pass.
- `RemovedEntries` counts cache files actually deleted (stale `.texcache` entries and abandoned
  temporary files); `RemovedBytes` is their actual byte size at deletion.
- Deletion failures are reported through diagnostics and excluded from both counts.
- An unchanged second pass returns `{ RemovedEntries = 0; RemovedBytes = 0 }`.

## Active project scope

- `ActiveProjectRoot`: canonical absolute path of the project's asset root (in the app, the
  resolved `assets` directory passed to `Assets.scan`).
- A cache entry is in scope iff its recorded `SourcePath` is under `ActiveProjectRoot` (canonical
  path prefix, respecting platform case sensitivity). Entries outside scope are never removed.
- Source verification:
  - `Missing`: source path under active root no longer exists → stale.
  - `Unreadable`: existence/attributes/content cannot be read → conservatively retain.
  - `Present`: compare `SourceSize` and `SourceLastWriteUtcTicks`; match → retain; differ → compute
    content revision; equal → retain; not equal → stale.

## Lifecycle of a cache file during cleanup

| Observed state | Outcome |
|---|---|
| Unrelated file in cache directory | Ignore |
| Temporary `.texcache.tmp-*` younger than 1 hour | Ignore (may be active write) |
| Temporary `.texcache.tmp-*` at least 1 hour old | Remove as abandoned |
| v1 / unsupported version / malformed/unreadable header / corrupt payload framing | Remove as unattributable stale |
| v2 header, source path outside active project root | Retain |
| v2 header, source under root, source missing | Remove |
| v2 header, source under root, source present, size+mtime match | Retain (fast path) |
| v2 header, source under root, source present, metadata differs, content revision matches | Retain |
| v2 header, source under root, source present, metadata differs, content revision differs | Remove |
| v2 header, source under root, source unreadable | Retain |
| v2 entry deletion blocked by another process holding it open/locked | Report through diagnostics and retain (readers keep complete data) |
| Delete/scan I/O error | Report through diagnostics; do not fail project load |

No state transition is based on total cache size, entry count or entry age beyond the temporary-file
rule. Cleanup runs before this process's texture preparation starts; completed final entries are
never rewritten in place (only atomic rename replaces them), and young temporary files protect
in-progress writes.
