# Research: Fast first-load BC7 texture preparation

**Feature**: `115-fast-bc7-encoding` | **Date**: 2026-12-27

All Technical Context unknowns are resolved below. Inputs: spec 115 and its 2026-12-27
clarifications (vendor a proven encoder; move both BC7 and BC5; allow ≤1 LSB alpha error on
opaque/constant-alpha regions; shared CPU budget capped at available cores).

## D1 — Encoder source: vendor `bc7enc` + `rgbcx` + `bc7decomp`

- **Decision**: Vendor Richard Geldreich's `bc7enc` repository (dual MIT / public domain) at commit
  `f66c2e489b07138f2673a2fb3d27c1aa1d565c48` under `native/bc7enc/`, keeping only what is used:
  - `bc7enc.c`, `bc7enc.h` — BC7 block encoder (modes 1/5/6/7)
  - `rgbcx.h`, `rgbcx_table4.h` — BC5 encode and decode (`encode_bc5`, `unpack_bc5`)
  - `bc7decomp.cpp`, `bc7decomp.h` — BC7 test-time decoder (`unpack_bc7`)
  - `LICENSE` — MIT/public-domain notice. `native/bc7enc/README.md` records the upstream URL,
    commit and used files.
- **Rationale**: Measured on the same 2048×2048 texture and 12 logical cores, BC7 level-0 encoding
  drops from **14,243 ms** (`BCnEncoder.Net` Balanced, all cores) to **409 ms** (`bc7enc` uber0,
  max partitions 64, linear weights; OpenMP harness) — ~35× faster; quality is comparable/better
  (below). The library is small, scalar C (no ISPC/vector toolchain), vendorable, and covers both
  BC7 and BC5 plus decoders.
- **Alternatives considered**:
  - Keep `BCnEncoder.Net`: rejected — it is the measured bottleneck (~30 s for a 2K display
    texture's full mip chain; `Fast` quality changed little in comparison).
  - `bc7e` / Intel `ispc_texcomp`: faster/vectorised options, but require ISPC or a heavier
    integration and a second BC5 path; rejected for this project's minimalism and build simplicity.
  - Write an in-house BC7 encoder: large, error-prone, no benefit over a proven vendored single-file
    implementation; rejected in clarification.

## D2 — BC7 encoder settings

- **Decision**: Per block: `bc7enc_compress_block_params_init` defaults, then
  `bc7enc_compress_block_params_init_linear_weights`, `m_uber_level = 0`,
  `m_max_partitions_mode = BC7ENC_MAX_PARTITIONS1` (64). For blocks whose 16 source texels share
  one alpha value, also set `m_use_mode5_for_alpha = false` and `m_use_mode7_for_alpha = false`
  (mode 6 only) so constant/opaque alpha stays within 1 LSB; varying-alpha blocks keep modes 5/7.
  Call `bc7enc_compress_block_init()` once before use.
- **Rationale**: Measured 2048² level 0 (12 threads / 1 thread):
  - uber0/parts64 linear: **409 ms / 1,828 ms**; RGB PSNR **43.40 dB**, max RGB error 18
  - uber4/parts64 linear: 998 ms / 4,285 ms; RGB PSNR 43.65 dB
  - Current `BCnEncoder.Net` Balanced: RGB PSNR **42.92 dB**, max RGB error 22
  - Alpha on the all-opaque test texture: max error 1 LSB for `bc7enc` (allowed by spec/FR-003),
    0 for the current encoder.
  - Existing synthetic checks with these settings: BC7 cutout 609 → 609 visible pixels (diff 0,
    tolerance 6) **PASS**; BC5 normal directions 100% within 5° **PASS**.
  - Linear weights keep one consistent metric for sRGB display and linear numeric formats (the
    sRGB flag lives in the GPU format, not the block bytes, and the current encoder also matched
    linear PSNR). uber0/parts64 already exceeds the quality bar and is the fastest default.
  - Why per-block mode-6-only for constant alpha: default modes 5/7 produced up to 3–4 LSB error on
    constant alpha (e.g. 128) patterns, violating FR-003; disabling modes 5/7 for the whole image
    brought constant alpha to ≤1 LSB but dropped the 028 cutout PSNR from 49.85 dB to 47.62 dB
    (below the 49.53 dB baseline). Selecting the restricted params only for constant-alpha blocks
    keeps 028 at 49.85 dB and cutout mask agreement 0.99997 while constant-alpha blocks stay ≤1 LSB.
- **Alternatives considered**: uber4 (higher PSNR, ~2.4× slower) and perceptual weighting (changes
  error distribution and complicates the PSNR/alpha acceptance criteria); both deferred unless
  validation shows a quality gap.

## D3 — BC5 encoding and decoding via `rgbcx`

- **Decision**: Encode BC5 with `rgbcx::encode_bc5(dst, blockPixels, 0, 1, 4)` on copied 4×4
  RGBA blocks — channels 0/1 (R/G) matching normal X/Y. Decode with
  `rgbcx::unpack_bc5(src, rgba, 0, 1, 4)` into a zeroed buffer with alpha set to 255, matching the
  measured current `BcDecoder` BC5 output (`R,G` populated, `B=0`, `A=255`).
- **Rationale**: Measured 2048×2048 BC5 level 0: **20.4 ms** single-threaded, **7.5 ms** on 12
  threads, versus the current managed BC5 full-chain measurement of ~2.0 s (the mip chain, ~0.08 s,
  now dominates normal-map preparation). `rgbcx::encode_bc5` needs no quality-level parameter;
  the existing 95%-within-5° fidelity check passes at 100%.
- **Alternatives considered**: Keep BC5 on `BCnEncoder.Net` — rejected by the clarification to move
  both formats and drop the managed encoder. Use `bc7enc` only for BC7 and keep a small managed
  decoder — rejected: `rgbcx` already in the vendored repo covers both.

## D4 — Native shim and shared CPU budget

- **Decision**: Add `native/texture_codec.cpp`, compiled as a C++17 shared library
  `native/libtexcodec.so`, exporting a C ABI (contract: `contracts/native-codec.md`). Implement a
  lazily-initialised global worker pool sized to `std::thread::hardware_concurrency()` (fallback
  1). Encode calls split the block grid into contiguous block-row ranges and submit them to the
  shared pool; a caller can request a thread cap (0 = use all pool threads). All concurrent callers
  share the same pool, so total compression threads never exceed available cores; a single
  preparation can use them all. Each block writes to its own output offset and reads only its own
  4×4 input block, so output is independent of chunking/thread schedule and deterministic.
  Decode entry points are single-threaded (used only for tests and tiny work). Initialise
  `bc7enc_compress_block_init()` and `rgbcx::init()` with `std::call_once`.
- **Rationale**: Solves the clarified shared-budget requirement in one place, keeps F# free of
  thread scheduling and pointer marshalling, and matches the project's existing native-lib pattern.
  The explicit thread cap lets tests prove byte-identical output at 1 thread versus all threads
  without changing production behaviour. Two cheap diagnostic getters (`sugoi_codec_worker_count`,
  `sugoi_codec_peak_active_workers`) expose the pool size and concurrent-job high-water mark so tests
  can assert the shared budget is never exceeded under simultaneous preparations.
- **Alternatives considered**:
  - F# `Parallel.For` + a global `SemaphoreSlim(ProcessorCount)`: workable but adds per-strip
    P/Invoke/pinning plumbing and still needs careful task-count bounding; rejected as more F#
    code for the same result.
  - Per-call OpenMP/thread creation: oversubscribes when multiple asset workers prepare
    concurrently, violating FR-007; rejected.
  - Single-threaded encoder relying on existing load workers: a single asset's textures prepare
    sequentially in one worker, so level-0 time would be ~1.8 s + mip/decode overhead and two
    workers only overlap different assets; rejected as slower and less predictable.

## D5 — Decoder and removing `BCnEncoder.Net`

- **Decision**: Implement `decodeLevel` using the vendored decoders: `bc7decomp::unpack_bc7` for
  BC7 and `rgbcx::unpack_bc5` for BC5 in the shim. Decode each padded 4×4 block and copy only the
  logical `width × height` pixels into a tight `width*height*4` output, so 1×1, 3×7 and 1025×513
  levels crop padding correctly. Remove the `BCnEncoder.Net` package reference from
  `Sugoi.fsproj`; update `TextureCompression.fs` imports/types to drop `BCnEncoder.*`.
- **Rationale**: `decodeLevel` is used only by `TextureFidelityTests`; using the vendored decoders
  removes the managed codec completely (no split encoder/decoder dependencies) and keeps the
  fidelity assertions measuring the real output. Measured BC5 decode channel fill matches current
  tests' expectations. `TextureCompressionTests`/`PanoramicSkydomeTests` etc. only need
  encode/cache APIs, which the shim covers.
- **Alternatives considered**: Keep `BCnEncoder.Net` only in the test project for decode — leaves a
  dependency and two codecs; rejected by the "drop old managed encoder where possible" decision.

## D6 — Native build, vendoring and packaging

- **Decision**: Extend `native/build.sh` to compile `bc7enc.c` as C (`gcc -O3 -fPIC -c`),
  `texture_codec.cpp` and `bc7decomp.cpp` as C++17 (`g++ -O3 -fPIC -std=c++17 -pthread -c`), link
  `libtexcodec.so` with `g++ -shared`, and keep `libcimgui.so` builds unchanged. Use `-O3` with no
  `-march=native` or other machine-specific flags (baseline instruction-set compatibility). Commit the
  vendored source; add `libtexcodec.so` to `native/.gitignore`. Add a `CopyTextureCodec` MSBuild
  target to both `Sugoi.fsproj` and `test/Sugoi.Tests.fsproj` (matching their existing
  `CopyImGuiBackend` targets) so `DllImport("texcodec")` resolves from the app/test output
  directory. Update `README.md` prerequisites/build instructions and `native/README.md`
  provenance/license notes. The library depends only on the system C/C++ runtime (no `libjbig`-style
  preload needed).
- **Rationale**: Matches the existing native asset workflow (`libcimgui.so`), keeps offline/clean
  builds deterministic via a pinned commit, and requires no new end-user install. `gcc` and `g++`
  are already required by `native/build.sh`.
- **Alternatives considered**: Downloading source at build time (network-dependent, unpinned) —
  rejected; a NuGet native package — unavailable/less controlled than vendoring the small source.

## D7 — Derived-cache invalidation

- **Decision**: Change `CodecVersion` in `core/TextureCompression.fs` from
  `bcnencoder-2.2.1/balanced/v2` to `bc7enc-f66c2e4/uber0-p64/rgbcx-bc5/v3`. Keep cache header
  format version 2, key material (canonical path, revision, interpretation tag, codec version) and
  all read/write/cleanup rules unchanged.
- **Rationale**: `cacheKeyFileName` hashes `CodecVersion`, so every old entry misses and
  regenerates under the new key; headers and payload validation remain compatible with spec 110/111
  contracts. Old-encoder files become unreferenced; existing prune rules (source changed/missing)
  are unchanged as required. Deterministic encoding means the new keys are stable across runs.
- **Alternatives considered**: Include encoder version inside the header (format bump) — unnecessary
  layout change; delete old files on upgrade — would change cleanup rules out of scope.

## D8 — Validation and measurement

- **Decision**: Capture pre-change baselines into `specs/115-fast-bc7-encoding/baseline.md` **before**
  removing `BCnEncoder.Net`: decoded PSNR/alpha quality on the named reference texture set in
  `quickstart.md` and cold timings for the display/cutout/normal/panorama textures, the SchoolPool
  environment, BC5, bypass and cache-hit paths. After the swap, compare the same measurements
  (PSNR within 0.5 dB, BC5/bypass/cache-hit within 5%). Keep timing assertions out of xUnit (flaky).
  Add headless tests for:
  - encode output sizes/formats and exact mip-level dimensions for edge sizes (existing tests keep
    passing);
  - byte-identical output when encoding the same input with 1 thread versus all threads, and across
    repeated/concurrent preparations;
  - BC7 cutout and BC5 normal fidelity thresholds through the native encoder + native decoder
    (existing `TextureFidelityTests` unchanged assertions);
  - NPOT decode cropping (e.g. 3×7, 1×1) returning exact `width*height*4` bytes;
  - old-`CodecVersion` cache entry miss and regeneration under the new key (and existing
    corrupt/truncated/temp cleanup tests still passing);
  - concurrent-preparation peak active jobs never exceed `sugoi_codec_worker_count()` (via the
    diagnostic getter) while output remains deterministic.
  Measure SC-001/SC-005 manually using the quickstart procedure on the reference desktop (cold
  cache, median of repeated runs), covering the named reference set (including the 4096×2048
  panorama), the SchoolPool environment, and BC5/bypass/cache-hit paths, comparing against
  `baseline.md`.
- **Rationale**: Aligns with spec SC-001..SC-005 and the project's headless test style; the
  determinism/concurrency tests exercise the shared-pool path without timing flakiness.
- **Alternatives considered**: Timing thresholds in CI — rejected (machine-dependent). In-repo
  benchmark binary — unnecessary; a small fsx snippet in `quickstart.md` suffices.

## Complexity Summary

The only new code outside `core/TextureCompression.fs` is the vendored codec tree and a small
native shim for marshalling + shared thread budget. No new F# module, screen, setting, cache format
or background subsystem is introduced, and the change removes the managed codec package.
