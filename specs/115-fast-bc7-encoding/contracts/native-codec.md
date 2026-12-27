# Contract: Native texture codec ABI (`libtexcodec.so`)

**Feature**: `115-fast-bc7-encoding` | **Date**: 2026-12-27

`libtexcodec.so` is an internal native library built from `native/texture_codec.cpp` and the
vendored `native/bc7enc/` sources. F# calls it through `DllImport("texcodec",
CallingConvention = CallingConvention.Cdecl)`. The library is CPU-only and never touches SDL, a
GPU device or the filesystem.

## Exported C ABI

```c
// All coordinates/pointers are borrowed for the duration of the call; the caller owns buffers.
// Returns 0 on success, non-zero on invalid arguments or internal failure.
int sugoi_bc7_encode(const uint8_t* rgba, int width, int height, uint8_t* outBlocks, int threads);
int sugoi_bc5_encode(const uint8_t* rgba, int width, int height, uint8_t* outBlocks, int threads);
int sugoi_bc7_decode(const uint8_t* blocks, int width, int height, uint8_t* outRgba);
int sugoi_bc5_decode(const uint8_t* blocks, int width, int height, uint8_t* outRgba);

// Verification/diagnostic getters (thread-safe; safe before first encode).
int sugoi_codec_worker_count(void);          // configured shared pool size, max(1, hardware_concurrency())
int sugoi_codec_peak_active_workers(void);   // highest concurrent encode jobs observed since process start
```

### Encode

| Aspect | Contract |
|--------|----------|
| `rgba` | Tight row-major RGBA8 pixels, `width * height * 4` bytes |
| `width`, `height` | Positive and multiples of 4 (the padded level dimensions produced by `padToBlocks`); `<= 0` or non-multiple returns non-zero |
| `outBlocks` | Tight row-major 16-byte BC7/BC5 blocks, `(width/4) * (height/4) * 16` bytes |
| `threads` | `0` = use all available pool workers; `> 0` = cap this call to at most that many concurrent chunk jobs (clamped to pool size); `< 0` returns non-zero |
| BC7 rules | Each 4×4 block is encoded independently with `bc7enc` uber 0 / max partitions 64 / linear weights; blocks whose 16 source alpha values are equal select mode 6 only (`m_use_mode5_for_alpha = false`, `m_use_mode7_for_alpha = false`) so constant/opaque alpha stays within 1 LSB, while varying-alpha blocks keep modes 5/7 for cutout quality; deterministic |
| BC5 rules | Each 4×4 block encodes source R→channel 0 and G→channel 1 via `rgbcx::encode_bc5`; deterministic |
| Buffer validation | Buffers are assumed allocated by the caller to the sizes above; F# validates pixel arrays before calling; the shim validates dimensions and returns non-zero without writing on invalid dimensions |

### Decode

| Aspect | Contract |
|--------|----------|
| `blocks` | Tight row-major BC7/BC5 blocks covering `ceil(width/4) * ceil(height/4)` blocks |
| `width`, `height` | Positive logical level dimensions (may be non-multiples of 4, e.g. 1×1, 3×7); `<= 0` returns non-zero |
| `outRgba` | Tight row-major RGBA8 pixels, `width * height * 4` bytes; partial edge blocks are cropped to the logical dimensions |
| BC7 decode | `bc7decomp::unpack_bc7` per block |
| BC5 decode | `rgbcx::unpack_bc5` (R/G channels); B is 0 and A is 255, matching the previous managed decoder's output |
| Threading | Single-threaded; decode is test-only |

## Threading and determinism

- **Shared CPU budget**: The shim owns one lazily-initialised global worker pool of
  `max(1, std::thread::hardware_concurrency())` threads. All concurrent encode calls submit work to
  this pool; the total number of threads performing compression never exceeds the pool size. A
  lone call with `threads = 0` may use every worker.
- **Chunking**: Encode splits the padded image into contiguous block-row ranges. Each job copies a
  4×4 block of pixels and writes its 16-byte output at the block's fixed offset; jobs share no
  mutable state (apart from the read-only encoder parameter struct).
- **Determinism**: For the same input and parameters, `outBlocks` is byte-identical regardless of
  `threads`, chunking, or concurrent callers. The shim must not introduce output-order dependence.
- **Initialisation**: `bc7enc_compress_block_init()` and `rgbcx::init()` run exactly once via
  `std::call_once` before the first encode/decode. The pool is created once; its constructor failure
  is returned as a non-zero status rather than thrown across the C ABI.
- **Thread safety**: Encode and decode may be called concurrently from multiple managed threads
  (multiple asset-load workers, sky preparation, tests). No global mutable codec state is written
  after initialisation. `sugoi_codec_worker_count` reports the fixed pool size; `sugoi_codec_peak_active_workers` reports the
  high-water mark of concurrent encode jobs observed (atomic maximum, 0 before any encode), so tests can
  assert the shared budget is never exceeded under simultaneous preparations.
- **Failure**: No C++ exception crosses the `extern "C"` boundary; entry points catch and return
  non-zero. F# raises `failwithf` on non-zero status.

## Cache interaction

The library has no cache knowledge. `core/TextureCompression.fs` continues to own byte sizing,
`padToBlocks`, cache key/store and `CodecVersion`; the shim only fills block payloads and decoded
pixel arrays. Changing `CodecVersion` (see `data-model.md`) invalidates previous cache entries
without changing the native contract.
