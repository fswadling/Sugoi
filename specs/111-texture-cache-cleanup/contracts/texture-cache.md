# Contract: Texture cache v2 attribution and stale cleanup

**Feature**: `111-texture-cache-cleanup` | **Date**: 2026-12-26 | **FRs**: FR-001–FR-012 |
**Supersedes**: cache header/key format in `specs/110-gpu-texture-compression/contracts/texture-cache.md`

## Cache key

The key material is unchanged except for the codec/format version bump:

```text
material = canonical(Path.GetFullPath sourcePath) | "\0" |
           sourceRevision | "\0" |
           interpretationTag | "\0" |
           CodecVersion
fileName = lowercaseHex(SHA-256(UTF8(material))) + ".texcache"
```

- `CodecVersion = "bcnencoder-2.2.1/balanced/v2"` (v2 invalidates v1 keys/headers).
- `sourceRevision` = lowercase hex SHA-256 of the source file stream.
- `interpretationTag` = `display`, `numeric`, `normal` (compressed entries only; `excluded` is never cached).
- Cache directory: `FFS_TEXTURE_CACHE` if set and non-empty; otherwise
  `<LocalApplicationData>/Sugoi/texture-cache`.

## File format v2 (little-endian)

```text
offset   size   field
0        4      magic "SGTC" (0x53 0x47 0x54 0x43)
4        4      formatVersion = 2 (u32)
8        1      formatCode (1 = Bc7Srgb, 2 = Bc7Linear, 3 = Bc5Linear)
9        1      interpretationCode (0 = Display, 1 = Numeric, 2 = Normal)
10       2      reserved = 0
12       4      width (u32)
16       4      height (u32)
20       4      mipLevels (u32)
24       4      levelCount (u32; must equal mipLevels)
28       8      sourceSize (u64; source file bytes, 0 when unavailable at write)
36       8      sourceLastWriteUtcTicks (i64; source UTC write ticks, 0 when unavailable at write)
44       4      sourcePathLength (u32; UTF-8 byte length, 1..32768)
48       P      sourcePath (P UTF-8 bytes; canonical absolute source path)
48+P     64     sourceRevision (ASCII lowercase hex SHA-256)
112+P    4*L    levelByteLengths (u32 each, L = levelCount)
...      ...    level bytes concatenated in level order
```

Header size is `112 + P + 4 * L`; payload size is the sum of the level lengths. The exact file size
must equal `header size + payload size`.

Validation on read (`tryReadCache`) and during cleanup:
- magic, `formatVersion = 2`, supported format/interpretation code, reserved bytes zero;
- format/interpretation agree: 1↔0 (`Bc7Srgb`/Display), 2↔1 (`Bc7Linear`/Numeric), 3↔2
  (`Bc5Linear`/Normal);
- `width/height > 0`, `mipLevels = levelCount = floor(log2(max(w,h))) + 1`;
- `sourcePathLength` in 1..32768, valid UTF-8, and `Path.IsPathFullyQualified sourcePath`;
- `sourceRevision` is exactly 64 lowercase hex characters;
- every level length equals `ceil(lw/4) * ceil(lh/4) * 16` for the level dimensions;
- file size is exactly header size + sum of level lengths.

Any failure is a cache miss for `tryReadCache` and stale for cleanup. Cleanup reads only the header,
source path/revision and level-length table (using file length for the exact-size check); it never
reads block payloads. Version 1 and malformed entries are unattributable stale entries and are
removed by cleanup.

## Write protocol

1. Compute the v2 header (source path/revision/interpretation from `PreparedTexture.Key`, source
   size/last-write UTC ticks from the source file if available, otherwise zero).
2. Write header + levels to a unique temporary file `finalPath + ".tmp-" + guid` in the cache
   directory, then atomically move/rename over the final path (overwrite).
3. On failure, delete the temporary file and report once through diagnostics; preparation continues.

Only compressed payloads are cached; uncompressed exceptions remain uncached.

## Cleanup entry point and scope

```fsharp
[<Struct>]
type CleanupReport =
    { RemovedEntries : int
      RemovedBytes : int64 }

val pruneStaleCache : projectRoot: string -> cacheDir: string -> CleanupReport
```

`state/SharedState.fs` exposes a callable seam:

```fsharp
val loadAssets : device: Gpu.Device -> audio: Audio.Context -> root: string -> cacheDir: string -> Assets.AssetManager
```

`loadAssets` calls `pruneStaleCache root cacheDir` synchronously, then `Assets.scan root device audio`.
`SharedState.create` calls `loadAssets gpu.Device audio "assets" (TextureCompression.defaultCacheDir ())`,
so cleanup completes before `Assets.scan` creates the texture loader or worker pool. `projectRoot` is
canonicalized with `Path.GetFullPath`; an entry is in scope only when its recorded `SourcePath` is
under that canonical root (platform path comparison).

## Cleanup rules

| Cache file | Action |
|---|---|
| Cache directory missing | Return `{0, 0}` |
| Unrelated filename | Ignore |
| `.texcache.tmp-*` with last-write UTC within 1 hour | Ignore (may be an active write) |
| `.texcache.tmp-*` at least 1 hour old | Delete as abandoned |
| `.texcache` with invalid/v1 header, malformed attribution, or corrupt payload framing | Delete as unattributable/malformed stale |
| v2 entry whose source path is outside `projectRoot` | Retain |
| v2 entry under `projectRoot`, source missing | Delete |
| v2 entry under `projectRoot`, source present, `sourceSize` and `sourceLastWriteUtcTicks` match current source | Retain (fast path; do not read source) |
| v2 entry under `projectRoot`, source present, metadata differs, content revision hash equals `sourceRevision` | Retain |
| v2 entry under `projectRoot`, source present, metadata differs, content hash differs | Delete |
| v2 entry under `projectRoot`, source unreadable | Retain conservatively |
| v2 entry whose deletion is blocked by another process holding it open/locked | Report through diagnostics and retain (never corrupt a reader) |

No valid completed entry is deleted because of total cache size, entry count or age.

A source state is:
- **Missing** when the path under the canonical root does not exist;
- **Unreadable** when attributes/content cannot be read (permissions/I/O errors) → retain;
- **Present** otherwise; compare `FileInfo.Length` and `LastWriteTimeUtc.Ticks` (~ `sourceLastWriteUtcTicks`),
  then if either differs compute `revisionOfFile` (same lowercase hex hash); hashing/read failure →
  retain.

## Reporting and failures

- `RemovedEntries` and `RemovedBytes` count every cache file actually deleted (stale entries and
  abandoned temporary files); bytes are the file length before deletion.
- Failed deletions are reported through `Diagnostics.reportf` (the existing non-fatal diagnostics
  surface), excluded from the report counts, and never abort cleanup or project load.
- `SharedState.loadAssets` prints one summary line on every cleanup pass, including zero:
  `texture cache cleanup: removed <N> entries (<B> bytes)`.
- A second cleanup with no changes returns `{0, 0}` and still prints the zero summary line (idempotent).
- A final cache file is never rewritten in place; completed entries are replaced only by atomic rename,
  so concurrent readers see the old or new complete file. Cleanup runs before this process starts
  texture preparation; unique temporary files and the young-temp rule protect in-progress writes.
- Source assets are never modified.
