# Quickstart: validating BC7 and BC5 GPU texture compression

**Feature**: `110-gpu-texture-compression` | **Date**: 2026-12-26

This guide proves the feature end to end. Implementation details live in
[data-model.md](./data-model.md), [contracts/](./contracts/), and the later `tasks.md`.

## Prerequisites

- .NET 10 SDK and the repository checked out at this branch.
- A desktop GPU whose SDL3 backend reports BC7 and BC5 sampling support (Vulkan/D3D12/Metal), or
  the validation-only `FFS_SIMULATE_GPU_CAPS` override for startup cases.
- `glslc` only if you edit shaders (`shaders/static.frag`, `shaders/cel.frag` → `.spv`). The
  compiled `.spv` files are committed.
- The shipped classroom, actor and prop assets (no Blender/exporter changes).

## 1. Headless checks (no GPU device needed)

```bash
dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~TextureCompression|FullyQualifiedName~TextureReport|FullyQualifiedName~GpuCapability|FullyQualifiedName~Assets"
```

Expected green tests cover:

| Area | Assertion |
|---|---|
| Byte accounting | `bytes` matches an independent per-level calculation for 1×1, 3×7, 1025×513, 4×4 and NPOT chains; compressed = `ceil(w/4)*ceil(h/4)*16` per level, uncompressed = `w*h*4`. Levels = `floor(log2(max(w,h)))+1`. |
| Format selection | Albedo/Emissive → `BC7_SRGB`, MetallicRoughness → `BC7_LINEAR`, eligible Normal → `BC5_LINEAR`; portrait → `RGBA8_LINEAR` + `out-of-scope`; tiny no-saving → `RGBA8_*` + `no-saving`. |
| Normal eligibility | Matching map compresses; signed depth (B < 128), varying alpha, or >2% >5° outlier map stays `RGBA8_LINEAR` + `extra-channels`. |
| Padding/mips | Partial block padding replicates the edge pixel; mip dims/last 1×1 level match the formula. |
| Fidelity | BC7 alpha cutout mask pixel count differs ≤1% from source; BC5 decoded normal directions differ ≤5° for ≥95% of texels. |
| Cache | Round-trip hit; changed source revision or interpretation misses; bad magic/truncated file is a miss; `.tmp-*` files are ignored (interrupted preparation never exposed). |
| Report | Rows sorted deterministically; roles merged for shared compatible uses; bypass empty iff compressed; TSV matches `contracts/texture-report.md`. |
| Capability | All four support combinations return the expected message/stderr text per `contracts/capability-check.md`. |

## 2. Runtime report and memory (SC-001, SC-004, SC-005)

```bash
export FFS_TEXTURE_REPORT=/tmp/sugoi-texture-report.tsv
export FFS_TEXTURE_CACHE=/tmp/sugoi-texture-cache
dotnet run
```

1. Enter **Play** (the editor workspace), load the **Classroom** environment (including the city
   scenery) and let loading settle.
2. Inspect `/tmp/sugoi-texture-report.tsv` (format in
   [contracts/texture-report.md](./contracts/texture-report.md)).
   - Every eligible albedo/emissive row shows `BC7_SRGB`, metallic/roughness `BC7_LINEAR`,
     eligible normals `BC5_LINEAR` (or `RGBA8_*` with a bypass reason).
   - Sum the `bytes` column and compare with the same asset revision's pre-feature resident
     texture measurement; expect at least 70% fewer bytes (SC-001). Dimensions and `mip_levels`
     equal the source.
   - Re-check the `1×1`, `3×7`, `1025×513` rows (or fixture rows) against an independent
     calculation matching the report `bytes` (SC-004).
3. In the editor's **Miscellaneous** panel, open **Texture report** and confirm the same rows and
   total are listed.
4. Edit one source texture in place (including a same-size edit). Reload the environment or
   restart the app; the report shows the new `revision` and the expected artwork with no manual
   conversion. Change a material slot's role in its glTF and reload: the row's roles/format follow
   the new use (SC-005).
5. Corrupt a referenced source file, reload: an actionable diagnostic names the asset and reason,
   no partial texture bytes remain charged; restore the file and retry successfully.

## 3. Residency cycle and sharing (SC-002)

1. Set up three zones whose environments are classroom-sized and independently textured. Visit all
   three; keep `FFS_TEXTURE_REPORT` enabled and optionally `FFS_LOAD_TIMING=1`.
2. Return to the first zone: it is already resident — the report does not change and no new
   texture creation/upload appears in the load timing (zero uploads on resident revisit).
3. Add enough rooms to exceed the 2 GiB budget with shared textures; unused rooms evict, shared
   textures remain valid for other users, and their bytes are deducted once when the final user is
   released.
4. Run ten load → forced eviction → release cycles; accounted memory returns to its starting
   value and the report returns to the same rows (no leaked entries).
5. Confirm the cache directory contains entries; a restart with unchanged sources is fast (cache
   hits) and produces the same report.

## 4. Visual checks (Story 2 / SC-003)

Compare matched fixed views against uncompressed references:

- Actor close-up and full-body views (hair, eyelashes, painted clothing): cutouts remain clear;
  visible mask pixel count changes ≤1% per view; skin/clothing colours match.
- Prop and classroom desk under changed light direction: highlights/surface relief follow the
  reference; desk stays opaque; skyline visible through windows.
- Normal-mapped prop: at least 95% of decoded normal directions differ ≤5° from the reference.
- A `normal` map with independent extra channel/signed depth remains uncompressed (report shows
  `extra-channels`) and preserves that information.
- Unexpected compression failure: a source that cannot be encoded produces a diagnostic naming
  the asset and reason, with no stale/blank substitution; correcting it and reloading succeeds.

## 5. Startup capability matrix (SC-004)

The editor and play modes share one startup path, so one launch per support combination covers
both modes and the eight SC-004 cases (if separate launch targets are ever added, repeat the same
four combinations per target). Run each support combination and check stderr + exit status before
any scene asset loads:

```bash
FFS_SIMULATE_GPU_CAPS=both dotnet run   # proceeds; normal loading
FFS_SIMULATE_GPU_CAPS=bc7  dotnet run   # stderr names device, BC7 and BC5, missing: BC5; exit 1
FFS_SIMULATE_GPU_CAPS=bc5  dotnet run   # stderr names device, BC7 and BC5, missing: BC7; exit 1
FFS_SIMULATE_GPU_CAPS=none dotnet run   # stderr names device, BC7 and BC5, missing: BC7, BC5; exit 1
```

Expected: all six unsupported cases (two modes × three missing combinations) stop before scene
loading, identify the device and every missing format, and exit non-zero. No compatibility mode
is offered. On real hardware, unset `FFS_SIMULATE_GPU_CAPS`; the real device is probed and
reported the same way (including any genuinely unsupported desktop device).

## 6. Cancellation and failure hygiene (FR-007, FR-009, SC-005)

- Switch zones repeatedly while an environment is decoding/preparing: cancelled loads leave no
  partial texture bytes charged and do not disturb textures still used by the active zone.
- Kill the process during first-time preparation: restart must still work (only a `.tmp-*` cache
  file may remain, which is ignored/regenerated).
- A failed load retry after correcting the source succeeds, as in step 2.5.

## 7. Shader rebuild (only after editing shader sources)

```bash
glslc shaders/static.frag -o shaders/static.frag.spv
glslc shaders/cel.frag -o shaders/cel.frag.spv
```

Both must match the contract in [contracts/material-uniform.md](./contracts/material-uniform.md).
