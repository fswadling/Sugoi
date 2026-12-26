# Research: BC7 and BC5 GPU texture compression

**Feature**: `110-gpu-texture-compression` | **Date**: 2026-12-26

All `NEEDS CLARIFICATION` items from Technical Context are resolved below. The spec's four
clarifications (2026-12-26) are inputs: sharing key = source path + content revision + material
interpretation/format; reporting = editor list + machine-readable dump; colour space = display
sRGB / numeric linear; edge padding = clamp-to-edge.

## D1 — Encoder library: BCnEncoder.Net 2.2.1

- **Decision**: Use the managed `BCnEncoder.Net` 2.2.1 package (`BCnEncoder.Encoder.BcEncoder`
  with `CompressionFormat.Bc7` / `Bc5`, `CompressionQuality.Balanced`; its `BcDecoder` for
  fidelity assertions). `BcEncoder.InputOptions.Bc5Component1/2` default to red/green, matching
  BC5 `R`/`G` normal axes. Encode each mip from a padded RGBA32 buffer with `GenerateMipMaps =
  false`.
- **Rationale**: It is already in the local NuGet cache (2.2.1 with
  `CommunityToolkit.HighPerformance` 8.4.0), is pure managed code (no native build or per-platform
  binaries, works on Windows/Linux/macOS), supports BC7 and BC5 encode plus decode, and
  `Balanced` targets the accepted quality threshold without the `BestQuality` cost.
- **Alternatives considered**:
  - Native `bc7enc_rdo` / `ispc_texcomp` / `Compressonator` / `texconv`: faster, but add a native
    build/vendoring burden and a second codec for BC5 (or BC7-only coverage); rejected for this
    cross-platform, minimalism-first project.
  - Hand-rolled BC7: large, error-prone; rejected.
  - `Fast` quality: faster but the library documents poor gradient handling; unacceptable for the
    painted/gradient artwork. `BestQuality` is too slow for ~370 textures on first run.
  - Existing SDL/SDL_image: no BC7/BC5 encoder.

## D2 — Where compression runs

- **Decision**: Prepare textures on the existing off-render-thread path for environments
  (`AssetLoad.decodeEnvironment` workers), and synchronously during eager scan for props/actors
  (the existing synchronous path for those assets), using the same `render/Texture.fs`
  `Texture.prepare` orchestrator (hash → cache → decode on miss → core pixel-level encode → cache
  store). `core/TextureCompression.fs` contains only pixel-level codec/selection/cache primitives
  and never decodes PNG/JPG. Render-thread acquire only creates the GPU texture and records
  compressed mip uploads; no BCn encoding on the render thread or inside the 4 ms frame upload
  budget.
- **Rationale**: Workers already read, parse and decode off-thread; encoding belongs beside
  decoding. Eager props/actors are already synchronous at `Assets.scan`; changing them to async
  is out of scope and would alter existing startup semantics. All paths share the cache so the
  dominant first-run cost is one-time.
- **Alternatives considered**:
  - Encode on the render thread: blocks frames, violates the upload budget; rejected.
  - Make actor/prop loading fully async: scope expansion with no new spec requirement; rejected.
  - Pre-build an offline tool: spec says the preparation method is a planning decision and the
    artist workflow must not require conversion; an on-demand automatic cache is simpler.

## D3 — Derived-data storage: content-addressed atomic disk cache

- **Decision**: A content-addressed cache of compressed payloads keyed by `(normalized source
  path, SHA-256 content revision, interpretation, codec version)`. One file per key stores a
  header + raw block bytes for every mip level (contract: `contracts/texture-cache.md`). Cache
  directory: `FFS_TEXTURE_CACHE` when set, otherwise the OS local application data cache under
  `Sugoi/texture-cache`. Writes go to a same-directory temporary file then atomic rename; reads
  validate the header, dimensions, format and per-level lengths, treating any mismatch or
  truncation as a miss (regenerate; best-effort delete). Any cache I/O failure is reported once
  and treated as a miss/no-store. Source files are never modified.
- **Rationale**: BC7 `Balanced` encoding ~370 textures (actors included) every launch/reload is
  too slow for normal editor and ten-cycle SC-002 validation, and BC7 is much more expensive than
  PNG decode. The cache also makes restart after a same-content relaunch fast. A content revision
  (not mtime/size) ensures same-size edits invalidate, and atomic rename guarantees an
  interrupted preparation is never exposed.
- **Alternatives considered**:
  - In-memory only: no restart speedup; ten load/evict cycles would re-encode every classroom;
    rejected.
  - Persist DDS/KTX files: BCnEncoder can emit them, but we would still need a reader/header
    parser and they carry mip/size assumptions; a small self-validating raw format is simpler
    and minimal.
  - Key on decoded pixels rather than source bytes: requires decode before a cache hit, defeating
    the fast path; source file bytes are deterministic and capture edits.

## D4 — Mip generation and clamp-to-edge padding

- **Decision**: Generate mips on the CPU with a 2×2 box average (clamped coordinates for odd
  dims), dims `max(1, w >> level)` / `max(1, h >> level)`, count `floor(log2(max(w,h))) + 1`.
  Before encoding each level, pad the logical level to `ceil(w/4)*4 × ceil(h/4)*4` by replicating
  the last valid pixel (clamp-to-edge), encode the padded level, and keep the block-aligned
  result. Compressed textures upload every level explicitly; `SDL_GenerateMipmapsForGPUTexture`
  is not used for compressed formats (SDL requires `SAMPLER | COLOR_TARGET` usage, and BC formats
  are not universally color-target formats).
- **Rationale**: The clarification fixes partial-block padding as clamp-to-edge; per-level
  control is only possible with explicit CPU mips. The stored block grid is
  `ceil(lw/4) × ceil(lh/4)`, so extra padded texels never increase storage and are not addressable
  through the texture's logical dimensions. Exact level dims match the existing GPU chain.
- **Alternatives considered**:
  - BCnEncoder's internal mip generation: cannot apply clamp-to-edge padding per level before
    block encoding; rejected.
  - GPU mip generation for compressed: SDL exposes no compressed mip-gen path; rejected.
  - Zero-fill padding: rejected by the clarification (could bleed false edge colour).

## D5 — Format selection and colour space

- **Decision**:
  - Albedo (environment/prop/actor) and emissive → `BC7RGBAUnormSRGB` (`Bc7Srgb`).
  - Packed metallic/roughness → `BC7RGBAUnorm` (`Bc7Linear`).
  - Eligible tangent-space normal → `BC5RGUnorm` (`Bc5Linear`).
  - Uncompressed exceptions → `R8G8B8A8UnormSRGB` for display roles, `R8G8B8A8Unorm` for numeric/
    normal/excluded.
  - Shaders stop calling `srgbToLinear` on albedo/emissive samples (hardware sRGB decode supplies
    linear values); the final gamma encode remains. Numeric samples stay linear. Normal maps use
    `uFlags.y = 2` so `static.frag` reconstructs `z = sqrt(max(0, 1 - x² - y²))` from BC5 R/G.
- **Rationale**: Satisfies the clarified sRGB display / linear numeric split and standard block
  format semantics. Hardware sRGB is the portable way to apply the exact sRGB transfer function;
  both currently authored shaders already do final `pow(1/2.2)` encode, so removing the input
  approximation preserves the visual pipeline. A single normal-mode flag in the existing `uFlags`
  vector avoids a uniform layout change.
- **Alternatives considered**:
  - Keep `R8G8B8A8Unorm` + shader `pow(2.2)` for display roles: would not express sRGB at the
    format level and would require special-casing compressed vs uncompressed; rejected.
  - Separate shader pipeline for two-component normals: more state, no benefit; rejected.
  - A new uniform vec4 for the normal flag: unnecessary; `uFlags.y` has spare values.

## D6 — Normal-map eligibility (BC5 or uncompressed)

- **Decision**: A `Normal` interpretation uses BC5 only when all hold:
  1. Alpha is constant `255` everywhere (no independent alpha information);
  2. No texel has negative Z (`2*B/255 - 1 < 0`, signed depth);
  3. At least **98%** of texels have an angle ≤ 5° between the stored normal
     `normalize(X, Y, Z)` and the two-component reconstruction
     `normalize(X, Y, sqrt(max(0, 1 - X² - Y²)))` (X = `2R/255-1`, Y = `2G/255-1`,
     Z = `2B/255-1`).
  Otherwise the map stays uncompressed linear RGBA8 with bypass reason `extra-channels`.
  The 2% margin leaves room for BC5 quantization while meeting SC-003's 95%-within-5° bar.
- **Rationale**: Grounded in the shipped assets: all 41 `*NRM*.png` files have opaque alpha and no
  negative Z; 40/41 pass a 96%+ recovery rate (the worst, `screen01_NRM.png`, has ~3% steep
  outliers); a 98% gate keeps the 95% SC-003 target achievable after encoding. Maps with genuinely
  independent channels or signed depth fail the checks and remain uncompressed.
- **Alternatives considered**:
  - Simple per-texel B-vs-reconstructed-Z tolerance: steep slopes legitimately exceed tight
    tolerances (observed up to 0.06+ error while directions still agree); rejected.
  - Always BC5 for normal slots: violates FR-003's independent-channel/signed-depth exception;
    rejected.
  - Check only alpha: misses independent blue/signed depth; rejected.

## D7 — No-memory-saving exception

- **Decision**: Compare exact chain totals before choosing compression: compressed bytes per
  level = `ceil(lw/4)*ceil(lh/4)*16`; uncompressed = `lw*lh*4`; sum over all levels. If
  compressed ≥ uncompressed, keep the role-appropriate RGBA8 format with bypass reason
  `no-saving`. This makes 1×1 and some tiny blocks uncompressed while 3×7/4×4+ normally compress.
- **Rationale**: Implements FR-010 literally ("no memory saving across the complete mip chain")
  and gives the report a concrete content-exception reason. Matches SC-004's edge samples
  (1×1, 3×7, 1025×513).
- **Alternatives considered**: fixed size threshold: less faithful to actual byte accounting;
  rejected.

## D8 — Resident identity, sharing and refcounts

- **Decision**: `ResidentKey = { Path; Revision; Interpretation }` (interpretation is
  Display/Numeric/Normal/Excluded; Display covers compatible albedo+emissive uses, as clarified).
  The existing `Loader.Textures` dictionary becomes keyed by `ResidentKey`; `TextureEntry` keeps
  `Refs` and accumulates the used `MaterialRole`s for reporting. Acquire increments refs (bytes
  newly resident = 0 on hit); release decrements and frees the GPU texture at zero, returning its
  exact `Bytes`. The content revision is the lowercase hex SHA-256 of the source file stream.
  Existing rollback/cancel paths release each acquired key, so final release/cancel/failure return
  memory and leave other users intact exactly as today. `EnvironmentLoaded.TextureKeys` becomes
  `ResidentKey array`.
- **Rationale**: Implements the clarified sharing rule and preserves the existing refcounted
  cache/eviction behavior (spec 050/053) without a second cache. Revision in the key means stale
  results are never reused and an edit creates a new resident while the old one remains valid for
  assets not yet reloaded.
- **Alternatives considered**:
  - Path-only key: cannot distinguish sRGB vs linear/normal interpretations of one source;
    rejected.
  - Content-hash key without path: would share residents across different paths, contrary to the
    clarification; rejected.
  - Re-parse mtime for revision: same-size edits may preserve mtime; rejected.

## D9 — Reporting surfaces

- **Decision**:
  - `Assets.textureReport` derives deterministic rows from `Loader.Textures` sorted by
    `(path, roles, format)`, with roles joined in canonical order, `mip_levels`, exact `bytes` and
    bypass reason code. Rows and formatted lines are cached on the manager and rebuilt only when
    the table changes (change bumps `TextureReportDirty`).
  - Editor: a collapsible "Texture report" section in the existing `Miscellaneous` panel (right
    dock) shows cached formatted lines in a scrollable `ImGui.beginChild` region plus total
    resident texture bytes. `ImGui.fs` adds `beginChild`/`endChild` P/Invokes against symbols
    already exported by the vendored `libcimgui.so`; no native rebuild and no new dock layout.
  - Machine-readable: when `FFS_TEXTURE_REPORT` names a path, the TSV file (contract:
    `contracts/texture-report.md`) is written at the end of `Assets.scan` and rewritten from
    `Assets.pump` whenever `TextureReportDirty` is set. The write is once per change, never per
    frame when unchanged.
- **Rationale**: Satisfies FR-005's "editor-inspectable list and machine-readable dump/log file"
  with no new dock node or native build, and gives SC-004/SC-001 a testable artifact. Caching
  protects the frame path and GC budget.
- **Alternatives considered**:
  - New docked "Textures" panel: requires changing the native dock layout and rebuilding
    `libcimgui.so`; rejected as unnecessary.
  - JSON dump: adds no information over TSV for a flat table and needs a serializer; TSV is plain,
    diffable and matches the project's machine-readable simplicity.
  - Always-on logging: noisy and allocates; rejected in favour of opt-in path + editor list.

## D10 — Desktop startup capability gate

- **Decision**: In `render/Gpu.fs`, a pure decision `capabilityFailure` takes
  `{ DeviceName; SupportsBc7; SupportsBc5 }` and returns `Some message` naming the device, both
  requirements and every missing format, or `None` when both are present. The probe queries
  `SDL_GPUTextureSupportsFormat` for `BC7RGBAUnorm` plus `BC7RGBAUnormSRGB` and `BC5RGUnorm`
  (type 2D, usage `Sampler`), and reads the device name from
  `SDL_GetGPUDeviceProperties` + `GetStringProperty "SDL.gpu.device.name"` (falling back to the
  driver name only in the probe, not the policy). `Shell.run` runs the gate immediately after
  `SDL.CreateGPUDevice`, before scene/asset scanning; on failure it writes the message to stderr
  (via `Diagnostics.reportf`), destroys the device/window, quits SDL and returns 1.
  For validation, an opt-in `FFS_SIMULATE_GPU_CAPS=both|bc7|bc5|none` overrides only the two
  booleans from the probe; it feeds the same decision and never enables a fallback or compatibility
  mode. Editor and play modes share this single startup path.
- **Rationale**: FR-004 requires the check before loading scene assets and forbids partial,
  software or uncompressed fallbacks. The pure decision is headlessly testable for all four
  combinations; the simulation hook supports SC-004's eight cases without special hardware while
  preserving the stop behaviour.
- **Alternatives considered**:
  - Check when textures are first created: too late (scene assets already load); rejected.
  - Query only BC7 UNORM: display uses SRGB, so SRGB support must be included; rejected.
  - No simulation hook: manual validation would require multiple GPUs or driver hacks; rejected.
  - Software-device detection heuristic: SDL exposes no reliable classification and the spec only
    forbids adding a fallback; rejected.

## D11 — Compressed mip upload through SDL_gpu

- **Decision**: Extend the upload copy type with a mip-level variant. Compressed levels are
  uploaded as one tightly packed copy per level (`PixelsPerRow = 0`, `RowsPerLayer = 0`, letting
  SDL derive pitch from the region's level width/height per the SDL header contract), with
  `GPUTextureRegion.MipLevel = level`, `W/H` = logical level dimensions, and
  `texture.Format` matching the role format. Compressed textures are created with
  `Usage = Sampler`, `NumLevels = level count`, logical width/height. Uncompressed exceptions keep
  the existing level-0 upload + GPU mip generation (`Usage = Sampler ||| ColorTarget`).
- **Rationale**: SDL's header specifies that zero row/row-per-layer fields mean tightly packed
  with the region's dimensions; a whole compressed level fits comfortably in the 256 MiB staging
  capacity for all shipped textures (largest 2048² BC7 = 4 MiB). One copy per level avoids
  block-row unit ambiguity and preserves explicit mip control. `NumLevels` and `Format` produce
  exact allocated size matching `SDL_CalculateGPUTextureFormatSize` per level (which the
  accounting formula mirrors).
- **Alternatives considered**:
  - Keep band-splitting per row for compressed: unnecessary for shipped sizes and requires
    block-row pitch units; rejected.
  - Use SDL's format-size helper as the accounting source: the pure formula is testable without a
    device and mirrors SDL's implementation; the helper can cross-check in quickstart.
  - GPU mip generation for compressed: not usable (see D4).

## D12 — Eager actor/prop path and excluded roles

- **Decision**: Props continue through `decodeEnvironment`/`buildSync` (now producing prepared
  textures) synchronously at scan. Actors prepare mesh albedo textures synchronously via the same
  `Texture.prepare` (role Albedo → Display). Portraits use interpretation `Excluded`: uncompressed
  `R8G8B8A8Unorm`, bypass reason `out-of-scope`, never compressed, still reported. UI, fonts,
  render targets, sky, and the white placeholder are untouched and not in the report table.
- **Rationale**: Matches FR-001's scope (environment/prop/actor material textures) and the spec's
  out-of-scope list (UI, fonts, portraits, render targets). Keeps existing load model and tests.
- **Alternatives considered**:
  - Compress portraits: out of scope; rejected.
  - Async actor loading: scope expansion; rejected.

## D13 — Content invalidation and reload semantics

- **Decision**: No new file watcher is introduced. Every (re)load reads and hashes the current
  source file; a same-content restart/reload hits the cache, a changed source (including
  same-size edits) has a new revision and misses to re-encode; a role change produces a different
  interpretation/key and a separate resident. Existing restart and environment reload workflows
  therefore reflect changes without manual conversion. Resident textures already loaded stay
  resident until their asset is released/reloaded.
- **Rationale**: Matches FR-008/SC-005 and US2's "usual asset reload" without inventing a hot
  reload subsystem.
- **Alternatives considered**: mtime watch/auto-recompress live: new subsystem not required by
  the spec; rejected.

## D14 — Error handling and cancellation

- **Decision**: Missing/corrupt source decode or encoder exceptions propagate as exceptions on
  worker/eager paths and become `LoadFailed` (environment) or reported/skipped assets (eager),
  with the source path and reason in the diagnostic; no partial GPU resource remains charged
  because acquisition is rolled back by existing cursor/asset cleanup. Prepared payloads of
  dropped/cancelled loads are GC'd without any GPU charge; cache writes are atomic and harmless.
  A failed load can be retried after correcting the source; neither the cache nor the loader
  substitutes stale/blank images.
- **Rationale**: Satisfies FR-007/FR-009/SC-005 and the constitution's Fail Loudly principle.
- **Alternatives considered**: silent fallback to uncompressed on encoder failure: prohibited by
  FR-009/FR-010; rejected.

## D15 — Validation strategy

- **Decision**:
  - Headless unit tests (`TextureCompressionTests`): exact bytes for 1×1, 3×7, 1025×513, 4×4 and
    mip dims; role/format selection and sRGB/linear split; normal eligibility cases (matching,
    signed depth, varying alpha, >2% outliers); savings exceptions; clamp padding; mip downsample
    dims/edges; BC7/BC5 encode→decode cutout pixel count (≤1%) and normal angle (≥95% ≤5°);
    cache round-trip, atomic/interrupted temp ignored, truncated/bad-magic miss, revision edit
    miss, role change miss.
  - Headless tests (`TextureReportTests`, `GpuCapabilityTests`): deterministic row ordering/TSV,
    roles/bytes/bypass codes; all four support combinations and message contents.
  - `AssetsTests`/`TestSupport` updates: keyed refcount/lifecycle helpers with fake textures,
    report cache invalidation; existing eviction policy tests unchanged.
  - Quickstart: GPU visual/memory/startup scenarios plus the simulated capability matrix; the SPIR-V
    shaders are rebuilt with `glslc` (`static.frag.spv`, `cel.frag.spv`).
- **Rationale**: Covers every measurable SC without requiring a GPU in CI; manual GPU steps cover
  the visual, memory and startup hardware behaviour.
- **Alternatives considered**: GPU-only integration tests: not available in headless CI and not
  the project's test pattern; rejected.
