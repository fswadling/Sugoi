# Quickstart: Validating stale texture cache cleanup

**Feature**: `111-texture-cache-cleanup` | **Date**: 2026-12-26

This guide validates the cache v2 attribution and cleanup behaviour end to end. Implementation
details live in [data-model.md](./data-model.md) and
[contracts/texture-cache.md](./contracts/texture-cache.md).

## Prerequisites

- .NET 10 SDK (or a runtime with roll-forward available for the test host).
- Repository checked out at the `111-texture-cache-cleanup` feature state.
- No GPU device is required for automated validation.

## 1. Headless checks (primary validation)

```sh
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~TextureCacheCleanupTests"
```

Expected green coverage:

| Area | Assertion |
|---|---|
| Header attribution | A stored compressed payload round-trips through v2 read/write and exposes its canonical source path, revision, interpretation and source metadata. |
| Deleted source | A cache entry whose source image was removed under the active project root is deleted; the report counts the entry and its bytes, and the source tree is unchanged. |
| Current source (fast path) | A cache entry whose source still exists with matching size and modification time remains and serves a cache hit without re-encoding. |
| Touched source | Touching the source changes mtime without changing content; cleanup hashes, confirms the revision, retains the entry. |
| Edited source | Changing source content (size or mtime) removes the superseded-revision entry; current entries for every interpretation remain valid. |
| Scope safety | Entries for paths outside the active project root (other project, unavailable external path) and entries for unreadable sources remain untouched. |
| Corrupt / legacy | Truncated, malformed, and v1 cache entries are removed as unattributable stale without preventing load. |
| Temporary files | Young `.texcache.tmp-*` files are retained; abandoned old temp files are removed and counted. |
| Startup wiring | `SharedState.loadAssets` runs cleanup before `Assets.scan` in a device-free temporary project/cache setup. |
| Idempotence / report | A second pass with no changes returns zero entries/bytes and the summary line reports zero; reported counts/bytes match deleted files. |
| No cap / performance | A cache with 1,000 valid entries, regardless of size or age, loses no valid entry; cleanup completes within 5 seconds with no texture decode/encode. |

Also run the existing cache tests to confirm v2 compatibility:

```sh
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~TextureCompressionTests"
```

## 2. Real-app startup check (optional, local machine)

Use a temporary cache so the developer's real cache is untouched:

```sh
export FFS_TEXTURE_CACHE=/tmp/sugoi-cache-cleanup-check
dotnet run
```

1. Let startup settle so actor/prop textures populate the v2 cache; close Sugoi.
2. Inspect one cache header or note a cached entry for a texture that is not loaded at startup.
   Back up and temporarily move/delete one such source image under `assets/` (or use a temporary
   project copy).
3. Restart Sugoi with the same `FFS_TEXTURE_CACHE`. Confirm stdout prints:
   ```text
   texture cache cleanup: removed <N> entries (<B> bytes)
   ```
   and the cache file for the missing source is gone, while current textures still hit the cache.
4. Restore the source image and restart; cleanup prints `texture cache cleanup: removed 0 entries (0 bytes)` and startup remains fast.
5. To verify one-time legacy cleanup, point `FFS_TEXTURE_CACHE` at a copy of an old v1 cache (or a
   temporary directory containing an old `.texcache` file) and restart; the unattributable files
   are removed and rebuilt on demand.

Confirm no source asset was modified by cleanup (`git status` on `assets/` after restoring).
