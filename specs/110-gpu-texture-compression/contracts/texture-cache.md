# Contract: Derived texture cache

**Feature**: `110-gpu-texture-compression` | **Date**: 2026-12-26 | **FRs**: FR-001, FR-008, FR-010, SC-005

## Purpose

Cache compressed BC7/BC5 payloads so unchanged sources are not re-encoded across restarts and
environment evict/reload cycles. Source files are never modified; this is derived data.

## Cache key

```
material = canonical(Path.GetFullPath sourcePath) | "\0" |
           sourceRevision | "\0" |
           interpretationTag | "\0" |
           CodecVersion
fileName = lowercaseHex(SHA-256(UTF8(material))) + ".texcache"
```

- `sourceRevision` = lowercase hex SHA-256 of the source file stream (same value as the report's
  `revision`).
- `interpretationTag` = `display`, `numeric`, `normal`, `excluded`.
- `CodecVersion` = a compile-time constant identifying encoder, quality and cache format
  (starts as `bcnencoder-2.2.1/balanced/v1`); changing encoder/quality/format bumps it.
- Cache directory: `FFS_TEXTURE_CACHE` if set and non-empty; otherwise
  `<LocalApplicationData>/Sugoi/texture-cache`. Created on first write.

## File format (little-endian)

```
offset  size  field
0       4     magic "SGTC" (bytes 0x53 0x47 0x54 0x43)
4       4     formatVersion (u32 = 1)
8       1     formatCode (1 = Bc7Srgb, 2 = Bc7Linear, 3 = Bc5Linear)
9       3     reserved (0)
12      4     width (u32)
16      4     height (u32)
20      4     mipLevels (u32)
24      4     levelCount (u32, must equal mipLevels)
28      4*L   levelByteLengths (u32 each, L = levelCount)
...           level bytes concatenated in level order
...      ?     trailing bytes are invalid (exact size must match)
```

Validation on read:
- magic, `formatVersion`, format code, `mipLevels = levelCount`, `width/height > 0`,
  `levelCount = floor(log2(max(w,h))) + 1`;
- every level length equals `ceil(lw/4) * ceil(lh/4) * 16` for the header format;
- header size + sum(lengths) equals file length.
Any failure, truncated file, or I/O error is a **cache miss** (not a load failure): the caller
re-encodes from the source. A mismatched/corrupt final file may be deleted best-effort before the
new write. A cache read I/O error is reported once through Diagnostics and treated as a miss;
a cache write error is reported once and ignored (rendering continues from the in-memory payload).

## Write protocol (atomicity)

1. Write the full header + levels to a unique temporary file in the cache directory
   (`.tmp-<guid>`), flush/close.
2. Atomically move/rename the temporary file to the final cache filename
   (`File.Move(..., overwrite: true)`).
3. On any failure, delete the temporary file and continue without caching.

A crash or interruption can leave only a temporary file; readers ignore temporaries and the final
filename never contains incomplete bytes. Concurrent preparation of the same key is allowed; the
rename is idempotent and last-writer-wins with identical bytes.

## Scope

- Only compressed payloads are cached. Uncompressed exceptions (`extra-channels`, `no-saving`,
  `out-of-scope`) are re-decoded cheaply and are not written to the cache.
- A cache entry never substitutes for source validation: the source file is read and hashed on
  every prepare; a changed source has a different revision/key and cannot hit a stale entry.
