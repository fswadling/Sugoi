# Implementation Plan: Fast first-load BC7 texture preparation

**Branch**: `115-fast-bc7-encoding` | **Date**: 2026-12-27 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/115-fast-bc7-encoding/spec.md`

## Summary

Replace the slow managed `BCnEncoder.Net` BC7/BC5 block codec with a small vendored native codec
(`bc7enc` for BC7, `rgbcx` for BC5, `bc7decomp` for test-time BC7 decoding) behind a thin C ABI
shim (`libtexcodec.so`, P/Invoked as `texcodec`). Manual Benchmarks on a 2048×2048 texture showed
BC7 level-0 encoding dropping from ~14.2 s to ~0.41 s on 12 threads (and ~1.8 s on one thread) at
comparable or better RGB quality, and BC5 from ~2.0 s to ~20 ms single-threaded (~7.5 ms on 12
threads). A shared, lazily-created native worker pool capped at `std::thread::hardware_concurrency()`
provides the agreed shared CPU budget across concurrent preparations and lets a lone preparation
use all cores. `core/TextureCompression.fs` keeps its selection, mip, padding, byte-math and cache
logic; only the codec seam and the derived-cache `CodecVersion` change. `BCnEncoder.Net` is removed
from the project once both formats and test decoding use the vendored library.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101); C (vendored encoder) and
C++17 (shim) built by `native/build.sh`.

**Primary Dependencies**: New vendored source from `bc7enc` at commit
`f66c2e489b07138f2673a2fb3d27c1aa1d565c48` (MIT/public domain): `bc7enc.c/.h`, `bc7decomp.cpp/.h`,
`rgbcx.h`, `rgbcx_table4.h`, `LICENSE`. `BCnEncoder.Net` 2.2.1 (and its transitive
`CommunityToolkit.HighPerformance`) is removed from `Sugoi.fsproj`. All other dependencies
unchanged.

**Storage**: Existing content-addressed derived texture cache (format version 2, header layout
unchanged). `CodecVersion` advances to a new value (`bc7enc-f66c2e4/uber0-p64/rgbcx-bc5/v3`), which
changes the cache key filename so old-encoder entries are not served and regenerate once.

**Testing**: Existing xUnit suite (`dotnet test test/Sugoi.Tests.fsproj`). `TextureCompressionTests`
and `TextureFidelityTests` continue to exercise encode/decode headlessly; add determinism across
thread counts, concurrent preparation, NPOT decode cropping and old-codec cache invalidation cases.

**Target Platform**: Linux x64 — the project's current and only supported desktop target per
`README.md` and the checked-in native libraries (spec 115 assumptions make this explicit; Windows
and macOS are out of scope for this feature).

**Project Type**: Desktop application (F# game + editor) with a local native helper library.

**Performance Goals**: SC-001 — cold preparation of a previously uncached 2048×2048 display
texture completes in ≤2 s on the 12-logical-core reference desktop and is ≥10× faster than the
current path (expected ~0.5–0.7 s including decode, mip chain and cache write); cold environment
texture preparation wall time falls ≥90%. BC5 must not regress and is expected to drop from
~2.0 s to ~0.1 s including mip generation.

**Constraints**: Preserve resident formats, dimensions, mip chains, per-level byte layout, memory
accounting, role/interpretation selection, bypass rules, clamp padding, failure handling and cache
contract; no fallback to a slower/uncompressed path; no block encoding on the render thread;
deterministic bytes across runs and thread counts; total compression threads never exceed available
cores across concurrent preparations; portable baseline build flags (`-O3`, no `-march=native` or
machine-specific flags); build and run with no end-user-installed toolchain; pre-change quality and
timing baselines are recorded for the named reference set in `quickstart.md` before the codec is
replaced.

**Scale/Scope**: Textures up to 4096×2048 panoramas and environments with 74–122 mostly-2048²
textures; one native codec library plus shim, one existing core module modified, build/test wiring
and documentation. No new F# modules, screens, settings or runtime modes.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | One small vendored encoder library + shim behind the existing `encodeCompressed`/`decodeLevel` seam; existing selection/mip/padding/cache code reused unchanged; removes the managed `BCnEncoder.Net` dependency (net dependency reduction). |
| II. Fail Loudly | PASS | Native entry points validate arguments and return status codes; the F# wrapper raises on non-zero status; a missing library raises `DllNotFoundException`; no fallback, no partial cache/charges. Existing `LoadFailed` and diagnostic paths unchanged. |
| III. Spec-First | PASS | Derived from `specs/115-fast-bc7-encoding/spec.md` and its four 2026-12-27 clarifications (vendored encoder; BC7+BC5 scope; 1-LSB alpha tolerance; shared CPU budget). |
| IV. Data-Oriented Architecture | PASS | `EncodedLevel`, `PreparedTexture`, cache entries and level buffers stay contiguous `byte array`s; the codec consumes/produces tight buffers directly; no object graphs or per-block allocations in F#. |
| V. Minimise GC Pressure | PASS | Encoding stays on the existing off-frame preparation paths; P/Invoke pins the existing blittable arrays (no extra copies); the native thread pool is created once; render loop and per-frame paths untouched. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — design keeps codec replacement at one seam, removes a managed
dependency, adds no fallback or runtime hot-path work, and confines new code to the existing native
build + core module + tests.

## Project Structure

### Documentation (this feature)

```text
specs/115-fast-bc7-encoding/
├── spec.md                  # Feature specification (clarified 2026-12-27)
├── plan.md                  # This file
├── research.md              # Phase 0 decisions and measurements
├── data-model.md            # Phase 1 entities, invariants and state changes
├── contracts/
│   └── native-codec.md      # C ABI, buffer layouts, error/determinism/concurrency contract
├── quickstart.md            # Named reference set, build/test/timing/cache validation guide
└── baseline.md              # Captured during implementation (T004): pre-change quality/timing baselines
```

### Source Code (repository root)

```text
native/
├── bc7enc/                  # NEW vendored source (pinned commit f66c2e4; MIT/public domain):
│                            #   bc7enc.c/.h, bc7decomp.cpp/.h, rgbcx.h, rgbcx_table4.h, LICENSE
├── texture_codec.cpp        # NEW C ABI shim: encode/decode entry points + shared worker pool
├── build.sh                 # MODIFIED: also build libtexcodec.so alongside libcimgui.so
├── .gitignore               # MODIFIED: ignore libtexcodec.so
└── README.md                # MODIFIED: provenance/license/build notes for the codec library
core/
└── TextureCompression.fs    # MODIFIED: P/Invoke encode/decode replacing BCnEncoder; bump CodecVersion
Sugoi.fsproj                 # MODIFIED: remove BCnEncoder.Net package; copy libtexcodec.so to output
test/
├── Sugoi.Tests.fsproj       # MODIFIED: copy libtexcodec.so to test output
├── TextureCompressionTests.fs  # MODIFIED/ADDED: determinism, concurrency, NPOT decode, cache-version tests
└── TextureFidelityTests.fs     # KEPT: existing cutout/normal thresholds now exercise native codec/decode
README.md                    # MODIFIED: build requirements mention native/libtexcodec.so
```

**Structure Decision**: Keep the existing flat domain-cluster layout. The codec is an
implementation detail of `core/TextureCompression.fs`, so no new F# module or compile-order entry
is added. Native code follows the existing `native/libcimgui.so` pattern: vendored source, a
`build.sh` product, copied next to the app/test binaries and resolved through
`DllImport("texcodec")`. The shared worker pool lives in the shim so every caller (environment
workers, eager prop/actor scan, sky preparation, tests) shares one CPU budget. `BCnEncoder.Net`
is removed from `Sugoi.fsproj` once tests decode through the vendored decoder too.

## Complexity Tracking

No Constitution Check violations to justify.
