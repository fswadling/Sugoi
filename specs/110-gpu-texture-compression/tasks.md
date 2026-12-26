# Tasks: BC7 and BC5 GPU texture compression

**Input**: Design documents from `specs/110-gpu-texture-compression/`

**Prerequisites**: `plan.md`, `spec.md`, `research.md`, `data-model.md`, `contracts/`, `quickstart.md`

**Tests**: The repository has an established headless xUnit suite and the spec defines measurable
acceptance criteria (SC-001…SC-005) plus independent tests per story, so verification tasks are
included below.

**Organization**: Tasks are grouped by user story (P1 → P1 → P2) so each story is independently
implementable and testable.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no incomplete dependencies)
- **[Story]**: User story label (`[US1]`, `[US2]`, `[US3]`); setup, foundational and polish tasks
  carry no story label
- Exact repository-relative file paths are included in every task

## Path Conventions

- Single desktop application repository: `core/`, `render/`, `world/`, `state/`, `editor/`,
  `screen/`, `shaders/`, `test/` at repository root (no `src/`/`tests/`).
- Design artifacts live under `specs/110-gpu-texture-compression/`.

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Add the encoder dependency and the ImGui binding needed by reporting.

- [x] T001 Add `BCnEncoder.Net` 2.2.1 package reference (with its `CommunityToolkit.HighPerformance` 8.4.0 dependency) to `Sugoi.fsproj` and verify the project restores/builds offline.
- [x] T002 [P] Add `beginChild`/`endChild` P/Invoke bindings (using the already-exported `igBeginChild_Str`/`igEndChild` symbols) to `render/ImGui.fs` for the scrollable report list.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Codec, cache, GPU upload, asset-loader integration and shader contract that every user
story builds on.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete.

- [x] T003 Create `core/TextureCompression.fs` with the `MaterialRole`, `TextureInterpretation`, `TextureFormat`, `BypassReason` enums, `ResidentKey`/`EncodedLevel`/`TexturePayload`/`PreparedTexture` types, role→interpretation mapping and format display names from `data-model.md`; insert the module after `core/Lru.fs` in the `Sugoi.fsproj` compile list.
- [x] T004 Implement exact per-level byte math, mip level dimensions/count (`floor(log2(max(w,h)))+1`), 2×2 box mip generation (clamped coordinates), clamp-to-edge 4×4 block padding, the normal eligibility scan (opaque alpha, non-negative Z, ≥98% of texels within 5°) and savings-based `selectFormat` in `core/TextureCompression.fs`.
- [x] T005 Implement BCnEncoder `Bc7`/`Bc5` `Balanced` single-level encode wrappers (padded RGBA input, `GenerateMipMaps = false`), decode helper for tests, streaming SHA-256 source-revision helper and the pixel-level preparation primitive (`selectFormat` → encode all padded mip levels → `PreparedTexture`, accepting already-decoded level-0 pixels) in `core/TextureCompression.fs`; no SDL image decoding or path I/O belongs in `core`.
- [x] T006 Implement the content-addressed disk cache in `core/TextureCompression.fs` per `specs/110-gpu-texture-compression/contracts/texture-cache.md`: key derivation (normalized path, revision, interpretation, codec version), `FFS_TEXTURE_CACHE`/local-app-data default dir, header validation, atomic temp-file + rename write, and corrupt/I/O miss handling with one-shot `Diagnostics` reporting.
- [x] T007 [P] Extend `render/Gpu.fs` for compressed mip upload: add the `TextureFormat → SDL.GPUTextureFormat` mapping and a mip-level copy variant that uploads one tightly packed level per copy (`PixelsPerRow = 0`, `RowsPerLayer = 0`, region level dimensions, `GPUTextureRegion.MipLevel = level`) while keeping the existing band-split path for raw level 0 (depends T003).
- [x] T008 Update `render/Texture.fs`: add `Format : TextureFormat` to `Texture`; implement `createFromPrepared` (compressed levels uploaded explicitly with `Sampler` usage, raw exceptions upload level 0 with GPU mips using `Sampler ||| ColorTarget`, `Bytes` from the prepared exact value); add `NormalTwoComponent` to `Material`/`makeMaterial`; add device-free `prepare`/`prepareWith` as the path-level orchestrator (stream/hash source → cache lookup → decode via `Texture.decode` only on a miss → call T005 pixel-level primitive → cache store) (depends T005, T006, T007).
- [x] T009 Update `world/AssetLoad.fs`: add `TextureUse`, replace `DecodedEnvironment.Images` with `Textures : Dictionary<TextureUse, PreparedTexture>`, collect each glTF material's `(path, interpretation)` uses (Albedo/Emissive→Display, MetallicRoughness→Numeric, Normal→Normal), and prepare each use once via `Texture.prepare` while preserving timing and `LoadFailed` handling (depends T008).
- [x] T010 Update `world/Assets.fs` and `world/EnvironmentAsset.fs`: key `Loader.Textures` by `ResidentKey` with `TextureEntry` metadata/roles, acquire from `PreparedTexture` via `Texture.createFromPrepared`, release at refcount zero returning exact bytes, change `EnvironmentLoaded.TextureKeys` to `ResidentKey array`, adjust cursor rollback/material resolution, prepare actor mesh albedo as `Albedo` and portraits as `Excluded` (depends T009).
- [x] T011 [P] Create `core/TextureReport.fs` with the `Row` type, canonical role/format/bypass code names, deterministic sorting, TSV formatting and cached line formatting; insert it after `TextureCompression.fs` in `Sugoi.fsproj` (depends T003).
- [x] T012 [P] Update `render/StaticMesh.fs` to write `uFlags.y` as `0.0` (none), `1.0` (full normal) or `2.0` (two-component BC5 normal) from `Material.HasNormal`/`Material.NormalTwoComponent` (depends T008).
- [x] T013 [P] Update `shaders/static.frag` and `shaders/cel.frag` per `specs/110-gpu-texture-compression/contracts/material-uniform.md`: remove manual `srgbToLinear` on albedo/emissive samples, reconstruct `z = sqrt(max(0, 1 - x² - y²))` when `uFlags.y > 1.5`, keep final gamma encode; recompile `shaders/static.frag.spv` and `shaders/cel.frag.spv` with `glslc` (depends T008).
- [x] T014 Update `test/TestSupport.fs` and existing test fixtures for the new `AssetManager`/`Loader`/`TextureEntry`/`EnvironmentLoaded`/`Texture`/`Material` record shapes so the suite compiles (depends T010, T011, T012).

**Checkpoint**: Foundation ready — all user stories can now proceed.

---

## Phase 3: User Story 1 - Keep more locations ready to visit (Priority: P1) 🎯 MVP

**Goal**: Eligible environment, prop and actor material textures are resident in BC7/BC5 with exact
memory accounting and shared/evicted residency, and reviewers can inspect the per-texture report.

**Independent Test**: Load the classroom + city, read the report and confirm formats/bytes (≥70%
fewer than the uncompressed revision); cycle three classroom-sized environments within the 2 GiB
budget and confirm a resident revisit uploads nothing and shared textures release once.

### Implementation for User Story 1

- [x] T015 [US1] Add report caching to `world/Assets.fs`: `ReportRows`/`ReportLines`/`ReportDirty` on `AssetManager`, dirty on scan/acquire/release, build sorted rows from `Loader.Textures`, expose `textureReport`/`textureReportLines`, and flush the TSV file when `FFS_TEXTURE_REPORT` is set (per `contracts/texture-report.md`) both at the end of `Assets.scan` and from `Assets.pump` when dirty; update `test/TestSupport.fs` for the added manager fields (depends T010, T011).
- [x] T016 [P] [US1] Add the "Texture report" collapsible scrollable list and total resident texture bytes to `editor/MiscPanel.fs` using the cached lines, and pass `shared` from `editor/Editor.fs` (depends T002, T015).

### Tests for User Story 1

- [x] T017 [P] [US1] Add `test/TextureCompressionTests.fs` covering exact bytes for 1×1, 3×7, 1025×513, 4×4 and NPOT chains, mip dims/count, clamp-to-edge padding, format selection and savings/no-saving exceptions, role→interpretation mapping, and cache hit/miss/revision change/interpretation change/corrupt/truncated/temp-file handling (depends T004, T005, T006).
- [x] T018 [P] [US1] Add `test/TextureResidencyTests.fs` covering role-aware resident sharing (same path/revision/interpretation shares, incompatible interpretations stay distinct), refcount acquire/release byte conservation, rollback/cancel/failure leaving no partial charge, deterministic report rows/TSV/lines including merged roles and bypass codes, and report-row `bytes`/total values for 1×1, 3×7 and 1025×513 edge samples matching the independent per-level calculation (depends T010, T011, T015).
- [x] T019 [US1] Register `TextureCompressionTests.fs` and `TextureResidencyTests.fs` in `test/Sugoi.Tests.fsproj` and run the US1 test subset to green (depends T017, T018).
- [ ] T020 [US1] Validate User Story 1 independently via `specs/110-gpu-texture-compression/quickstart.md` §1–§3: classroom report formats/bytes, ≥70% byte reduction, three-room residency/revisit zero uploads, shared texture release, and ten load/evict/release cycles returning accounted memory (depends T015, T016, T019).

**Checkpoint**: User Story 1 is functional and independently testable.

---

## Phase 4: User Story 3 - Check minimum desktop GPU support at startup (Priority: P1)

**Goal**: Desktop startup requires BC7 and BC5 sampling support on the selected device and fails
loudly before any scene asset loads when either is missing.

**Independent Test**: Run startup under all four format-support combinations; both-supported
proceeds, all three unsupported combinations print the device and missing formats to stderr and
exit non-zero before scene loading.

### Implementation for User Story 3

- [x] T021 [US3] Implement `TextureCapability`, `probeTextureCapability` (SDL 2D `Sampler` queries for `BC7RGBAUnorm`, `BC7RGBAUnormSRGB` and `BC5RGUnorm`; device name from `SDL.gpu.device.name`; validation-only `FFS_SIMULATE_GPU_CAPS` override) and the pure `capabilityFailure` message in `render/Gpu.fs` per `specs/110-gpu-texture-compression/contracts/capability-check.md` (depends T007).
- [x] T022 [US3] Call the capability gate in `Shell.fs` immediately after `SDL.CreateGPUDevice` (before window claim, pipeline creation or asset scan); on failure print the message to stderr via `Diagnostics.reportf`, destroy the GPU device and window, quit SDL and return exit code 1 (depends T021).
- [x] T023 [P] [US3] Add `test/GpuCapabilityTests.fs` covering all four support combinations (message includes device, both requirements and every missing format), the pass case, and `FFS_SIMULATE_GPU_CAPS` parsing; register it in `test/Sugoi.Tests.fsproj` (serialize this registration with T019/T025, which also edit that file) (depends T021).
- [x] T024 [US3] Validate the startup capability matrix (four support combinations; the one startup path covers both editor and game modes, so four runtime executions cover all eight cases) using `specs/110-gpu-texture-compression/quickstart.md` §5 with `FFS_SIMULATE_GPU_CAPS`, confirming stderr and non-zero exit before scene loading for the three unsupported combinations (each covering both modes) (depends T022, T023).

**Checkpoint**: Startup capability gate works independently of texture compression content.

---

## Phase 5: User Story 2 - Preserve artwork during editing and play (Priority: P2)

**Goal**: Artists trust the compressed result visually, can edit sources in place, and can reuse a
source in a different role without manual conversion or stale results.

**Independent Test**: Compare fixed actor/prop/classroom views and mask/normal metrics against
uncompressed references; edit a texture in place and change a material role, then reload/restart
and verify current artwork, failure diagnostics and retry.

### Tests for User Story 2

- [x] T025 [US2] Add `test/TextureFidelityTests.fs` using BCnEncoder decoders: BC7 alpha-cutout mask pixel count differs ≤1% from source, BC5 normal directions differ ≤5° for ≥95% of texels, and normal eligibility rejects signed-depth/varying-alpha/>2%-outlier maps while accepting a matching map; register it in `test/Sugoi.Tests.fsproj` (serialize this registration with T019/T023, which also edit that file) (depends T004, T005).
- [x] T026 [P] [US2] Extend `test/AssetsTests.fs` with edit/reload/role-change/corruption coverage: same-size source edit produces a new revision and cache miss, role change produces a distinct key/format, corrupt/missing source produces an actionable diagnostic with no partial charge and succeeds on retry, and stale/truncated cache entries are never used (depends T006, T010, T015).
- [ ] T027 [US2] Validate User Story 2 visually and behaviourally via `specs/110-gpu-texture-compression/quickstart.md` §2, §4 and §6: actor close-up/full-body cutouts and colour, prop/classroom lighting and opacity, normal-mapped prop relief/directions, same-size edit, role change, corrupt-source retry, and cancellation hygiene (depends T013, T025, T026).

**Checkpoint**: All three user stories are independently functional.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Cleanup and end-to-end validation across all stories.

- [x] T028 Review `world/Assets.fs`, `render/Texture.fs` and `render/Gpu.fs` for a redundant uncompressed GPU copy after compression, dead `createFromDecoded`/unused helpers, and per-frame allocations when the report is unchanged; clean up as needed.
- [x] T029 Run `dotnet build` and `dotnet test test/Sugoi.Tests.fsproj` in full; fix type/compile errors, diagnostics and compile-order issues introduced across `Sugoi.fsproj` and test modules.
- [ ] T030 Execute the complete `specs/110-gpu-texture-compression/quickstart.md` §1–§7 validation (SC-001…SC-005 measurements, startup matrix, visual checks, cache interruption, cancellation) and record results; confirm implementation matches `specs/110-gpu-texture-compression/contracts/` and `data-model.md`.

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: no dependencies; T001–T002 can start immediately.
- **Foundational (Phase 2)**: depends on Setup; blocks all user stories. Within it, T003 → T004 → T005 → T006 are sequential; T007 can run after T003; T008 depends T005–T007; T009 depends T008; T010 depends T009; T011 depends T003; T012/T013 depend T008; T014 depends T010–T012.
- **User Story 1 (Phase 3)**: depends on Foundational; T015 → T016; T017/T018 parallel after T015/T010; T019 after T017/T018; T020 after T015/T016/T019.
- **User Story 3 (Phase 4)**: depends on Foundational (Gpu/T007); T020 ordering does not block it — T021 → T022/T023; T024 after T022/T023.
- **User Story 2 (Phase 5)**: depends on Foundational; T025/T026 after their inputs; T027 after T013/T025/T026.
- **Polish (Phase 6)**: depends on all user stories; T028 → T029 → T030.

### User Story Dependencies

- **US1 (P1)**: depends on Foundational only.
- **US3 (P1)**: depends on Foundational's `render/Gpu.fs` work only; can run in parallel with US1.
- **US2 (P2)**: depends on Foundational; integrates with US1 via the report/reload paths but remains independently testable via fidelity and reload checks.

### Parallel Opportunities

- Setup: T001 and T002 are independent files.
- Foundational: T011, T012 and T013 are parallel after their inputs (different files); T007 is parallel with T004–T006 after T003.
- US1: T016 parallel with T017/T018; T017 and T018 write different test files (T019 registers both).
- US3: T022 (`Shell.fs`) and T023 (`test/GpuCapabilityTests.fs`) parallel after T021.
- US2: T025 (new fidelity test file) and T026 (`test/AssetsTests.fs`) parallel after their inputs.
- **Shared-file serialization**: T019, T023 and T025 all edit `test/Sugoi.Tests.fsproj`; run them serially (or have one developer own that file) even when US1, US3 and US2 are otherwise worked in parallel.

---

## Parallel Example: Foundational + US1

```bash
# After T003/T008/T010 complete:
Task: "T011 Create core/TextureReport.fs report formatting"
Task: "T012 Update render/StaticMesh.fs uFlags.y packing"
Task: "T013 Update shaders/static.frag and cel.frag, recompile SPIR-V"

# Parallel US1 test authoring:
Task: "T017 Add test/TextureCompressionTests.fs"
Task: "T018 Add test/TextureResidencyTests.fs"
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Setup (T001–T002).
2. Complete Foundational (T003–T014).
3. Complete User Story 1 (T015–T020).
4. **STOP and VALIDATE**: run US1 tests and quickstart §1–§3 independently.
5. This is the shippable MVP: compressed residency, exact accounting, sharing/eviction and report.

### Incremental Delivery

1. Setup + Foundational → compression, cache, upload, loader and shader contract ready.
2. Add US1 → validate memory/residency/report (MVP).
3. Add US3 → validate startup capability matrix.
4. Add US2 → validate fidelity, edit/reload/role-change and failure recovery.
5. Polish → full build, tests and quickstart validation.

### Parallel Team Strategy

After Foundational completes:
- Developer A: US1 report/residency tests and validation (T015–T020).
- Developer B: US3 capability gate and startup tests (T021–T024).
- Developer C (after Foundational): US2 fidelity/reload tests and visual validation (T025–T027).
- Serialize test-module registration: T019, T023 and T025 edit the same `test/Sugoi.Tests.fsproj`; one developer (or a single ordered pass) should apply those edits.

---

## Notes

- `[P]` marks different-file parallel work; tasks sharing `Sugoi.fsproj` or a module are kept sequential.
- Tests are included because the repo's test suite is the headless verification channel for the
  measurable SCs; GPU visual/memory/startup checks run through `quickstart.md`.
- Every task references its exact file; `specs/110-gpu-texture-compression/contracts/` is the source
  of truth for report TSV, cache binary format, capability message and shader uniform contracts.
- Keep source assets untouched and never introduce an uncompressed/software/partial fallback.

---

## Phase 7: Convergence

- [X] T031 Make texture report roles reflect current users: carry the acquiring `MaterialRole` with each recorded texture key through `world/Assets.fs` and `world/EnvironmentAsset.fs` (including cursor rollback and actor acquisitions), decrement/remove the role from `TextureMeta.Roles` when its final user releases while bumping `Loader.Version`, and add `test/TextureResidencyTests.fs` coverage for role retraction and a same-interpretation role change per FR-005 / contracts/texture-report.md (partial)
- [X] T032 Reconcile the texture report byte total with residency accounting as guaranteed by `contracts/texture-report.md`: explicitly account for eager actor/prop and already-resident shared texture bytes separately from the 2 GiB environment budget (without changing eviction behaviour), and add a headless reconciliation assertion in `test/TextureResidencyTests.fs` per FR-006 / contracts/texture-report.md (contradicts)
- [X] T033 Include MiB alongside the exact byte count in `TextureReport.formatLine` in `core/TextureReport.fs` and assert the editor line format in `test/TextureResidencyTests.fs` per contracts/texture-report.md editor surface / FR-005 (partial)
