# Feature Specification: Fast first-load BC7 texture preparation

**Feature Branch**: `main` (feature directory `115-fast-bc7-encoding`)

**Created**: 2026-12-27

**Status**: Draft

**Input**: User description: "The process of computing the textures on first loading a new asset is quite slow - speed up first-time texture preparation (BC7/BC5 compression) without changing quality, formats, memory or cache behaviour."

## Clarifications

### Session 2026-12-27

- Q: For the faster BC7 compression, should we vendor an existing proven encoder library or write our own encoder from scratch? → A: Vendor an existing proven fast BC7 encoder (MIT/public-domain C source) and build it alongside the existing native libraries.
- Q: Should BC5 normal-map compression also move to the new vendored encoder, or stay on the current implementation for now? → A: Move both BC7 and BC5 to the new vendored encoder and drop the old managed encoder where possible.
- Q: Is a 1-LSB alpha difference on otherwise opaque pixels acceptable, or must alpha round-trip exactly? → A: Allow at most 1 LSB alpha error in opaque/constant-alpha regions; cutout masks and opacity thresholds stay within existing guarantees.
- Q: When textures for a new asset are being prepared in the background, how should CPU parallelism be managed? → A: Use a shared CPU budget across active preparations: total compression threads never exceed available cores, and a single preparation may use them all.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Enter a newly loaded location without waiting minutes (Priority: P1)

As a player or editor user, when I first load a location, prop or actor whose textures have never been prepared on this machine, I want its textures to be ready in seconds rather than minutes so I can start playing or editing promptly.

**Why this priority**: First-time preparation of a single 2048×2048 display texture currently takes roughly 14–30 seconds on a 12-core desktop, and an environment has dozens of such textures. This is the dominant cost of cold asset loading.

**Independent Test**: On fixed reference hardware with a warm filesystem, time preparation of a previously uncached 2048×2048 display texture (decode, compression and full mip chain) and a representative set of textures before and after the change. Compare elapsed times and confirm the render thread never performs compression.

**Acceptance Scenarios**:

1. **Given** a display texture that has never been prepared, or whose source has changed, **When** it is first loaded, **Then** preparation completes in under 2 seconds on the reference desktop and at least 10× faster than the current path, with the full mip chain and unchanged dimensions.
2. **Given** several textures referenced by one asset, **When** it is prepared within the existing worker limits, **Then** the asset becomes ready proportionally faster without exceeding the existing concurrent-payload memory bound.
3. **Given** a texture that has already been prepared and cached, **When** the same asset is loaded again, **Then** no preparation work repeats and loading remains fast.

---

### User Story 2 - Trust the prepared artwork (Priority: P1)

As an artist, I want colour, silhouettes, surface normals and lighting to look the same as with the current preparation so faster loading does not cost image quality.

**Why this priority**: A speed-up is only acceptable if the visual guarantees of the existing compression feature are preserved.

**Independent Test**: Run the existing texture fidelity checks and compare matched near/far views of reference colour, cutout and normal-mapped assets against the current outputs.

**Acceptance Scenarios**:

1. **Given** fine hair, eyelashes and painted clothing, **When** the texture is prepared and displayed, **Then** the visible cutout pixel count changes by at most 1%, and opacity thresholds behave as before.
2. **Given** a normal-mapped surface, **When** it is prepared and lit, **Then** at least 95% of decoded normal directions remain within five degrees of the source, and channels that must be preserved are still preserved.
3. **Given** any display or numeric texture, **When** prepared, **Then** its resident format, sRGB/linear interpretation, mip count and bypass decisions are unchanged, and decoded colour quality is no worse than the current output beyond the stated tolerance.

---

### User Story 3 - Upgrade without stale or inconsistent results (Priority: P2)

As a user upgrading Sugoi, I want existing derived cache entries from the previous preparation to be invalidated once and regenerated cleanly, and I want the same source to always produce the same prepared bytes.

**Why this priority**: The derived-data cache must never serve output produced by an incompatible preparation, and non-deterministic output would undermine cache correctness and reproducibility.

**Independent Test**: Seed a cache with an entry written by the current path, load under the new path, and verify a miss followed by regeneration. Prepare the same source repeatedly with different thread counts and compare bytes.

**Acceptance Scenarios**:

1. **Given** cached compressed entries produced before this change, **When** the asset is loaded after the change, **Then** those entries are treated as misses and regenerated, and subsequent loads hit the newly generated entries.
2. **Given** the same source content and material interpretation, **When** it is prepared repeatedly with different thread counts or scheduling, **Then** the prepared bytes are identical.
3. **Given** truncated, corrupt or interrupted cache entries, **When** loading, **Then** existing miss/regenerate and cleanup behaviour is unchanged.

---

### User Story 4 - Keep failures actionable and targets supported (Priority: P3)

As a developer or user, I want preparation failures to remain diagnosable and recoverable, and I want every supported desktop build to run without requiring extra tools installed by the user.

**Why this priority**: Speed must not compromise the existing failure contract or portability.

**Independent Test**: Exercise missing/corrupt sources and failed preparation on the supported desktop target (Linux x64); verify diagnostics, clean rollback and a successful retry after correction.

**Acceptance Scenarios**:

1. **Given** a missing or corrupt source, or a preparation failure, **When** the asset is loaded, **Then** the error identifies the asset and reason, no partial resource charge remains, and a corrected asset can be retried.
2. **Given** the supported desktop target (Linux x64), **When** the project is built and run through the normal process, **Then** preparation works with no additional end-user toolchain or runtime installation, and the existing GPU format capability gate is unchanged.

---

### Edge Cases

- Tiny images, narrow strips, non-power-of-two and odd dimensions (for example 1×1, 3×7, 1025×513) must preserve edge pixels, partial-block padding and every mip level.
- Very large or wide images (for example 4096×2048 panoramas) must complete within the performance target and retain the full distance-detail chain.
- Fully opaque and constant-alpha textures: alpha must remain within 1 LSB of the source and must never fall below the existing opacity threshold.
- Concurrent preparation of several textures on multiple workers must remain within the existing memory bound, avoid degrading each other through oversubscription, and produce deterministic bytes.
- A source edited in place, a role/interpretation change at the same path, and an upgrade from entries written by the previous preparation must all invalidate correctly.
- Failure, cancellation or interruption during preparation must leave no partial cache entry and no partial byte charge.
- Correctness must not depend on optional CPU instruction-set features beyond each supported target's baseline.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Sugoi MUST make first-time preparation of previously unseen or changed display and numeric material textures at least 10× faster than the current path on the same hardware, with a 2048×2048 texture completing decode, compression and full mip-chain preparation in under 2 seconds on the reference desktop.
- **FR-002**: Prepared output MUST remain compatible with the existing compression contract: resident formats (BC7 sRGB, BC7 linear, BC5 linear and RGBA8 bypass), dimensions, mip counts, per-level byte layout, GPU upload behaviour and reported memory accounting MUST be identical.
- **FR-003**: Visual quality MUST meet the existing fidelity guarantees. BC7 alpha cutout visible pixels MUST remain within 1% of the source; BC5 normal directions MUST remain within five degrees for at least 95% of texels; decoded colour quality on the named reference texture set (recorded in `quickstart.md`) MUST NOT fall more than 0.5 dB PSNR below the current preparation; decoded channels in constant-alpha or opaque regions MUST remain within 1 LSB.
- **FR-004**: Material interpretation and selection MUST be unchanged: role-to-interpretation mapping, sRGB/linear choice, normal eligibility, memory-saving bypass decisions, clamp-to-edge padding and mip dimensions MUST behave exactly as before.
- **FR-005**: Preparation MUST be deterministic: for a given source content, interpretation and preparation version, the prepared bytes MUST be identical across repeated runs and independent of thread count or scheduling on the same build.
- **FR-006**: The derived cache MUST treat results from the previous preparation as incompatible. After upgrading, existing compressed entries MUST miss and regenerate once; cache keying by path, content revision and interpretation, atomic writes, corruption handling, stale-entry cleanup and pruning rules MUST remain unchanged.
- **FR-007**: Preparation MUST continue to run off the render thread where it does today, and the render thread MUST NOT perform block compression. Compression work MUST draw from a shared CPU budget capped at the available core count across all active preparations, with a single preparation permitted to use all available cores when no other preparation is active. CPU use MUST respect the existing worker and outstanding-payload limits and must not worsen concurrent-preparation memory bounds.
- **FR-008**: Failure behaviour MUST be preserved: missing or corrupt sources and failed preparation MUST surface an actionable diagnostic identifying the asset and reason, leave no partial charges, and allow a retry after correction. Silent fallback to uncompressed or stale content is prohibited.
- **FR-009**: The change MUST build and run on the project's supported desktop target (Linux x64) through the existing build process, with no extra end-user runtime or toolchain installation and no change to the existing GPU capability requirements.
- **FR-010**: BC5 normal-map preparation MUST also use the new vendored preparation and MUST NOT regress in output or speed. Decode, hashing, mip generation, bypass and cache-hit paths MUST preserve their output and not become materially slower.

### Key Entities

- **Source texture**: the artist's image, its path, content revision, dimensions and material interpretation.
- **Prepared texture**: the CPU-side compressed payload (format, mip levels, bytes) handed to the render thread and cached.
- **Derived cache entry**: the stored prepared payload with its attribution; valid only for the matching source revision, interpretation and preparation version.
- **Reference benchmark set**: the fixed, named set in `quickstart.md` — a 2048×2048 colour/display texture, an alpha-cutout texture, a 2048×2048 eligible normal map, another 2048×2048 display texture, a 4096×2048 panorama, and the SchoolPool environment — used for before/after timing and quality comparison. Pre-change baseline metrics are captured before the codec is replaced.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: On the reference desktop, cold preparation of a previously uncached 2048×2048 display texture completes in at most 2 seconds and is at least 10× faster than the current path measured on the same machine; the same holds for a set of at least five representative textures, and cold-load texture preparation wall time for a reference environment falls by at least 90%.
- **SC-002**: All existing texture fidelity checks pass. On the named reference colour, cutout and normal textures in `quickstart.md`, decoded RGB PSNR is no more than 0.5 dB below the pre-change baseline, opaque pixels remain opaque with channel deviation at most 1 LSB, cutout visible pixel counts stay within 1%, and normal directions stay within five degrees for at least 95% of texels.
- **SC-003**: After an upgrade, every pre-existing compressed cache entry misses and is regenerated once; subsequent loads hit; corrupt, truncated and interrupted entries still miss and clean up; identical sources produce byte-identical payloads across repeated runs and thread counts.
- **SC-004**: Missing/corrupt inputs and preparation failures produce actionable diagnostics, leave zero partial charges, and succeed on retry after correction. No block compression runs on the render thread; concurrent preparation stays within the existing worker payload bound and never exceeds the available core count across simultaneous preparations.
- **SC-005**: The supported desktop target (Linux x64) builds through the existing build process and passes the headless checks with no new end-user installation; BC5, bypass and cache-hit paths show no material slowdown (within 5% of the pre-change baseline measurement).

## Assumptions

- Profiling established that first-time cost is dominated by BC7 block compression (roughly 14–30 seconds for a 2048×2048 texture on 12 logical cores, versus about 2 seconds for BC5, under 1.1 seconds for decode, under 0.1 seconds for mip generation and under 0.04 seconds for hashing). Decode, hashing and mip-generation changes are out of scope except where needed to meet the target.
- The reference desktop is a 12-logical-core x86-64 machine with the source files warm in the OS filesystem cache; comparisons use the same machine before and after and report medians over repeated cold preparations. The exact reference texture paths and the SchoolPool environment are listed in `quickstart.md`; baseline quality and timing values are captured before the codec is replaced.
- The project's supported desktop target is Linux x64 (per `README.md` and the checked-in native `.so` libraries); Windows/macOS builds are out of scope for this feature.
- The accelerated preparation will use an existing proven encoder vendored as source and built within the project's existing native build pipeline, not a newly written in-house block encoder. The end user installs nothing extra. The specific encoder, its parameters and its threading strategy are planning decisions.
- The existing specs for GPU texture compression and texture-cache cleanup remain binding: formats, reporting, startup GPU capability checks, cache directory layout, attribution and pruning rules do not change except for the preparation version identifier that invalidates old entries once.
- Both BC7 (display/numeric) and BC5 (normal maps) preparation will move to the vendored encoder. The previous managed encoder dependency may be removed where no remaining use (including test decoding of compressed output) requires it; BC5 output and performance must not regress.
- Artist workflows, source asset files, asset referencing and the environment memory budget/eviction policy are unchanged. No new runtime mode or user-facing setting is introduced.
- Random-noise or synthetic stress inputs may take longer than game artwork; the performance target applies to representative shipped textures.
