# Data Model: Fast first-load BC7 texture preparation

**Feature**: `115-fast-bc7-encoding` | **Date**: 2026-12-27

This feature changes the codec implementation behind `core/TextureCompression.fs`; it does not add
new persisted types or alter the texture/cache/residency data model from spec 110/111. The
following records the unchanged entities, the changed preparation-version value, and the small
native-boundary/thread-budget contract.

## Entities

### Source texture

| Field | Type | Notes |
|-------|------|-------|
| `Path` | string | Source image path; canonicalized when deriving a cache key |
| `Revision` | string | SHA-256 of source bytes, 64 lowercase hex |
| `Interpretation` | `Display \| Numeric \| Normal \| Excluded` | Derived from material role |

Unchanged from spec 110.

### Prepared texture (`PreparedTexture`)

| Field | Type | Notes |
|-------|------|-------|
| `Key` | `ResidentKey { Path; Revision; Interpretation }` | Same as spec 110 |
| `Width`, `Height` | int | Logical level-0 dimensions |
| `MipLevels` | int | `floor(log2(max(w,h))) + 1` |
| `Format` | `Bc7Srgb \| Bc7Linear \| Bc5Linear \| Rgba8Srgb \| Rgba8Linear` | Unchanged selection rules |
| `Payload` | `CompressedLevels of EncodedLevel array \| RawPixels of byte array` | Contiguous per-level bytes |
| `Bytes` | int64 | Same independent byte math as spec 110 |
| `Bypass` | `BypassReason option` | Unchanged |

`EncodedLevel` remains `{ Width : int; Height : int; Data : byte array }` with logical level
dimensions and a tightly packed compressed block payload:
- BC7/BC5 level data length = `ceil(Width/4) * ceil(Height/4) * 16` bytes.
- Only the codec that fills `Data` changes; dimensions, ordering and sizes do not.

### Cache entry (`CacheEntryAttribution` / header v2)

Unchanged: magic `SGTC`, format version 2, format/interpretation codes, width/height/mips/level
table, source path/revision/size/mtime attribution. Validation and cleanup rules from spec
110/111 remain binding.

The cache key filename hash material remains
`canonicalSourcePath \0 revision \0 interpretationTag \0 CodecVersion`, with one changed value:

| Value | Old | New |
|-------|-----|-----|
| `CodecVersion` | `bcnencoder-2.2.1/balanced/v2` | `bc7enc-f66c2e4/uber0-p64/rgbcx-bc5/v3` |

Consequences:
- Every previously written compressed entry maps to a different filename, so it is never served;
  the new key misses, prepares from source and writes a fresh entry on first load.
- Raw/excluded payloads remain uncached.
- No header layout or cleanup rule changes; old-codec files are simply unreferenced (and still
  cleaned by the existing source-missing/changed rules).

### Native codec boundary (ephemeral)

| Concept | Definition |
|---------|------------|
| Encode input | Tight RGBA8 pixels, padded dimensions (multiples of 4), length `paddedWidth * paddedHeight * 4` |
| Encode output | Tight block payload, length `(paddedWidth/4) * (paddedHeight/4) * 16`, row-major blocks |
| Decode input | Tight block payload covering `ceil(width/4) * ceil(height/4)` blocks |
| Decode output | Tight RGBA8 pixels `width * height * 4` cropped to logical dimensions |
| BC5 channels | Encode R→channel 0, G→channel 1; decode fills R/G from channels, B=0, A=255 |
| Thread budget | One process-global pool with `max(1, hardware_concurrency())` worker threads, shared by all encode calls; optional per-call thread cap (0 = all pool threads) |
| Diagnostics | `sugoi_codec_worker_count()` (pool size) and `sugoi_codec_peak_active_workers()` (concurrent encode-job high-water mark, atomic max, 0 before first encode) |

Validation rules:
- Encode requires positive dimensions that are multiples of 4 and exact input/output buffer lengths.
- Decode requires positive logical dimensions and the exact block payload length.
- Invalid arguments or internal failures return a non-zero status from the native entry point; the F#
  wrapper raises with dimensions/format context. No partial result is cached.
- Encoding is pure per block: the same input produces identical bytes regardless of thread count,
  chunking or schedule.
- The peak active encode-job count MUST never exceed `sugoi_codec_worker_count()` across concurrent
  preparations.

### Reference benchmark set and baseline (validation)

The fixed set is named in `quickstart.md`: `034_floor01_2.png` (colour/display),
`028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png` (alpha cutout),
`070_towel01_NRM.png` (eligible normal/BC5), `073_M_window_frames_BaseMap.png` (display),
`assets/skies/SummerCity.png` (4096×2048 panorama), and the `SchoolPool` environment. Before the codec
is replaced, pre-change quality (PSNR/alpha) and timing baselines are recorded in `baseline.md` for
comparison after the swap.

## State transitions (per texture use)

```text
prepared? ── cache key (new CodecVersion) hit ──> reuse PreparedTexture
     │
     └─ miss ──> decode source ──> selectFormat (unchanged) ──> mip chain + clamp padding (unchanged)
                    │                                                        │
                    │                                                        ▼
                    │                                       native encode per level (BC7/BC5)
                    │                                                        │
                    │                                                        ▼
                    │                                       store cache under new key (compressed only)
                    ▼
             failed/corrupt source or native error ──> LoadFailed / diagnostic, no cache write, no partial charge
```

Unchanged bypass path (`RawPixels`, e.g. 1×1 or ineligible normals): no native encode and no cache
entry, as today.
