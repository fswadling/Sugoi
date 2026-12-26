# Implementation Plan: BC7 and BC5 GPU texture compression

**Branch**: `110-gpu-texture-compression` | **Date**: 2026-12-26 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `specs/110-gpu-texture-compression/spec.md`

## Summary

Replace uncompressed `R8G8B8A8` GPU texture residency for eligible environment, prop and actor
material textures with **BC7** (colour, colour-with-alpha, emissive, packed metallic/roughness) and
**BC5** (eligible tangent-space normals). Source files, asset references, dimensions and the full
mip chain are preserved. Compression runs on the existing off-render-thread preparation path and
reuses the existing reference-counted shared texture cache, exact byte accounting and environment
LRU. A content-addressed derived-data cache avoids repeating encode work across restarts and
evict/reload cycles. Desktop startup refuses to run when the selected device lacks BC7 or BC5
sampling support, naming the device and every missing format, writing to stderr and exiting
non-zero. Every texture's role, dimensions, format, bytes and bypass reason is exposed in an
editor-inspectable list and a machine-readable TSV dump. Uncompressed residency is kept only for
non-preservable channels, out-of-scope uses and no-saving content exceptions.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`, workspace SDK 11.0.101)

**Primary Dependencies**: `SDL3-CS` 3.4.14.1 (`SDL_gpu` formats, upload, format queries, device
properties), `SDL3_image` (decode), `BCnEncoder.Net` 2.2.1 (new: managed BC7/BC5 encoder/decoder,
already present in the local NuGet cache) with `CommunityToolkit.HighPerformance` 8.4.0, `Prime`
11.5.2, existing `JoltPhysicsSharp`/audio dependencies unchanged.

**Storage**: Existing image assets on disk (PNG/JPG). New content-addressed derived block cache on
disk (small header + raw block level payloads), default under the OS local application data cache
for Sugoi and overridable with `FFS_TEXTURE_CACHE`; no database.

**Testing**: xUnit 2.9.2 headless tests (device-free where possible; BCnEncoder decoders for
fidelity metrics) + FsCheck 3.4.0; manual GPU scenarios in [quickstart.md](./quickstart.md).

**Target Platform**: Desktop Windows/Linux/macOS via SDL3 GPU backends (Vulkan/D3D12/Metal), as
assumed by the spec. Headless workflows that never initialise graphics stay unaffected; mobile and
older GPUs are out of scope; the single executable's startup path covers both editor and game
modes.

**Project Type**: Desktop application — narrative game plus in-engine editor.

**Performance Goals**: At least 70% fewer resident texture bytes for the classroom + city
(SC-001); three classroom-sized environments resident together within the existing 2 GiB budget
with zero texture uploads on a resident revisit (SC-002); preserve the existing 4 ms/frame upload
budget; the derived cache removes repeated encode work on restarts and evict/reload cycles.

**Constraints**: BC7 and BC5 hardware sampling are mandatory (no partial/software/uncompressed
fallback); 2 GiB environment budget and eviction policy unchanged; exact per-level block/texel
accounting; clamp-to-edge padding for partial 4×4 blocks; display roles sRGB and numeric roles
linear; source files untouched; no per-frame allocations when the report is unchanged.

**Scale/Scope**: ~281 shipped PNG/JPG textures; Classroom ~100 textures (34×2048², 66×1024², 2×512²,
1×2172×724); actors ~170 textures; 3 classroom-sized environments in the residency cycle; edge
fixtures include 1×1, 3×7 and 1025×513.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Gate | Status | Evidence |
|------|--------|----------|
| I. Minimalism | PASS | Reuses the existing loader, worker pool, texture cache/LRU and report patterns. One new core module (codec/selection/cache) plus a small report module; no new pipeline, fallback path or compatibility mode. The disk cache is justified by repeated BC7 encode cost across the three-environment/reload cycle. |
| II. Fail Loudly | PASS | Missing/corrupt sources and unexpected encode failures become `LoadFailed`/reported failures; the startup capability gate stops with a diagnostic and non-zero exit. Cache corruption is an expected cache miss that regenerates from source, never a substitute image. |
| III. Spec-First | PASS | All decisions derive from spec 110 and its 2026-12-26 clarifications. |
| IV. Data-Oriented Architecture | PASS | Structs for `Texture`, `ResidentKey` and prepared metadata; contiguous `byte[]` per level; existing mutable tables and refcounts preserved. |
| V. Minimise GC Pressure | PASS | Encode/decode/cache work stays on workers or cold scan paths; no per-frame allocations when the report is unchanged; hot-path render records unchanged except flag packing. |
| Narrative principles N–I–V | N/A | Narrative subsystem only. |

**Post-Phase 1 re-check**: PASS — the design adds no violations (see Complexity Tracking).

## Project Structure

### Documentation (this feature)

```text
specs/110-gpu-texture-compression/
├── plan.md              # This file
├── research.md          # Phase 0 output
├── data-model.md        # Phase 1 output
├── quickstart.md        # Phase 1 output
├── contracts/
│   ├── texture-report.md
│   ├── texture-cache.md
│   ├── capability-check.md
│   └── material-uniform.md
└── tasks.md             # Phase 2 output (/speckit-tasks — not created here)
```

### Source Code (repository root)

```text
core/
├── TextureCompression.fs     # NEW: role→interpretation mapping, format selection, normal
│                             #   eligibility, savings check, mip box-downsample, clamp-to-edge
│                             #   block padding, exact per-level byte math, BCnEncoder encode/decode
│                             #   wrappers, source revision hash, content-addressed disk cache;
│                             #   pixel-level preparation primitive only (no SDL decode/path I/O).
└── TextureReport.fs          # NEW: report row type + deterministic TSV/line formatting.

render/
├── Gpu.fs                    # Compressed mip upload copy; capability probe (`SDL_GPUTextureSupportsFormat`,
│                             #   device name from `SDL.gpu.device.name`); pure capability failure message;
│                             #   validation-only simulated-capability env override.
├── Texture.fs                # `PreparedTexture` upload; role-aware sRGB/linear SDL formats; exact
│                             #   `Bytes`; `Texture.Format`; `Material.NormalTwoComponent`; path-level
│                             #   CPU `prepare` orchestrating hash → cache → decode → core encode.
├── StaticMesh.fs             # Encode `uFlags.y` as 0/1/2 (none/full/two-component normal).
└── ImGui.fs                  # Add `beginChild`/`endChild` bindings for the scrollable report list
                              #   (symbols already exported by the vendored libcimgui).

world/
├── AssetLoad.fs              # Worker prepares textures per (path, interpretation) into
│                             #   `DecodedEnvironment.Textures`; role collection from glTF materials.
├── Assets.fs                 # Role-aware resident key/refcount table; prepared-based acquire/release;
│                             #   actor albedo compression; excluded portraits; report cache + TSV flush
│                             #   (at end of scan and on dirty pump).
└── EnvironmentAsset.fs       # `TextureKeys : ResidentKey array`.

shaders/
├── static.frag (+ .spv)      # Remove manual `srgbToLinear` for albedo/emissive (hardware sRGB);
│                             #   reconstruct Z for two-component normals (`uFlags.y > 1.5`).
└── cel.frag (+ .spv)         # Remove manual `srgbToLinear` for actor albedo (hardware sRGB).

editor/
├── Editor.fs                 # Pass `shared` to `MiscPanel.draw`.
└── MiscPanel.fs              # "Texture report" collapsible section: cached rows + total bytes.

Shell.fs                      # Capability gate right after device creation, before any asset scan.
Sugoi.fsproj                  # BCnEncoder.Net 2.2.1 PackageReference; compile the two core modules.
test/
├── TextureCompressionTests.fs  # NEW: selection, eligibility, savings, padding, mip dims, bytes,
│                               #   encode/decode fidelity, cache round-trip/corruption/revision.
├── TextureReportTests.fs       # NEW: row building, deterministic TSV, bypass/format codes.
├── GpuCapabilityTests.fs       # NEW: all four support combinations + message/stderr contract.
├── AssetsTests.fs              # Update for role-aware keys/report; lifetime accounting.
└── TestSupport.fs              # Update manager/record fixtures for new fields.
```

**Structure Decision**: Keep the existing flat domain-cluster layout. `core/TextureCompression.fs`
and `core/TextureReport.fs` are dependency-free structural utilities (only BCnEncoder/stdlib), placed
after `core/Lru.fs` in the `.fsproj` compile list. `render/Texture.fs` owns the SDL decode and
preparation orchestration (it already exposes worker-safe `decode`), while `world/AssetLoad.fs`
collects material roles and posts `PreparedTexture` values to the render thread. No new top-level
directory or project is introduced.

## Phase 0: Outline & Research

All unknowns are resolved in [research.md](./research.md): encoder choice, compression timing and
worker integration, derived-data cache, mip generation and clamp-to-edge padding, format/colour
space selection, normal-map eligibility, savings rule, resident identity/refcounts, reporting,
startup capability gate, compressed mip upload, eager actor/prop path, and validation strategy.

## Phase 1: Design & Contracts

- [data-model.md](./data-model.md) — enums, prepared/encoded structures, resident key/entry,
  report row, capability probe, validation rules and lifecycle.
- [contracts/texture-report.md](./contracts/texture-report.md) — TSV columns, codes, sorting and
  trigger.
- [contracts/texture-cache.md](./contracts/texture-cache.md) — cache key derivation, binary header,
  atomic write and corruption handling.
- [contracts/capability-check.md](./contracts/capability-check.md) — probe semantics, message
  format, exit behaviour and simulation hook.
- [contracts/material-uniform.md](./contracts/material-uniform.md) — sampler format per role and
  `uFlags.y` normal-mode contract.
- [quickstart.md](./quickstart.md) — runnable validation scenarios for the acceptance criteria.

## Complexity Tracking

No Constitution Check violations to justify.
