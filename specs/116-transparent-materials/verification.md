# Verification: Alpha transparency for static materials

**Feature**: `116-transparent-materials` | **Updated**: 2026-12-27

## Automated checks (completed)

- `glslc shaders/static.frag -o shaders/static.frag.spv` — succeeded.
- `dotnet build` — succeeded (0 warnings, 0 errors).
- `dotnet build test/Sugoi.Tests.fsproj` — succeeded.
- Focused headless filter:
  ```
  DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --no-build \
    --filter "FullyQualifiedName~GltfTests|FullyQualifiedName~TextureCompressionTests|FullyQualifiedName~TextureCacheCleanupTests|FullyQualifiedName~AssetsTests|FullyQualifiedName~EnvironmentBatchTests|FullyQualifiedName~ZoneTests|FullyQualifiedName~FrameStatsTests"
  ```
  result: **186 passed, 0 failed**.
- `DOTNET_ROLL_FORWARD=Major timeout 15s dotnet run --no-build` — app started and ran
  without crashing or shader/pipeline errors until terminated by the timeout (no
  interactive visual inspection performed).
- Full suite (`DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --no-build`):
  **1004 passed, 1 failed, 1005 total**. The single failure is the pre-existing
  `GameplayStateTests` Classroom part-count mismatch (expected 348, local asset 238)
  recorded in `baseline.md`; no feature test failed.

Covered headlessly:
- glTF `alphaMode` defaults/OPAQUE/MASK/BLEND parsing, `alphaCutoff` defaults/values,
  unknown-mode diagnostic naming material/value, asset-load `LoadFailed` context.
- `analyzeAlpha` opaque/partial/binary cases; cache v3 alpha round-trip and invalid-code /
  v2 invalidation; cleanup stale handling.
- Effective-opacity table (declared modes, factor clamping/saturation, binary cutout,
  near-opaque partial alpha).
- Transparent/opaque primitive split, mixed-part split, transparent counts/draw runs and
  submitted triangles; mask/opaque stay in opaque groups.
- `sortTransparent` ordering/stability/change reporting; camera-only reorder without
  opaque upload flags; culling and hidden-layer exclusion; reset; transparent clean-frame
  and camera-reorder zero-allocation assertions; opaque-only camera-move zero work/flags.
- Environment release/reload clearing and restoring transparent state.

## Manual validation status (pending on reference desktop)

- `T001` GPU/visual baseline: recorded as pending in `baseline.md` (headless environment
  did not capture frame time or screenshots).
- `T027` Midori School performance/regression comparison against baseline: pending
  reference-desktop run per `quickstart.md` §4.
- `T030` Midori School manual visual validation per `quickstart.md` §3 and §5: pending
  interactive editor/play session.

The following acceptance checks are planned for that session: factor/texture-alpha glass
visibility, `glass02` near-opaque blending, opaque `BLEND`-marked walls and frames,
cutout fences/patterned glass, opaque glass-named materials, layered pane/actor/wall
ordering, editor/play/layer/reload transitions, stats, cache v2→v3 upgrade, and MSAA /
colour matching.
