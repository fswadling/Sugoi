# Quickstart: Validating alpha transparency for static materials

**Feature**: `116-transparent-materials` | **Date**: 2026-12-27

This guide proves the feature end to end. Exact types, field layouts and rules live in
[data-model.md](./data-model.md), [contracts/](./contracts/), and the later `tasks.md`.

## Prerequisites

- .NET 10 SDK (`dotnet build`, `dotnet test`).
- Local project assets, including the Midori School environment (`assets/environments/MidoriSchool`).
  They are not tracked by git.
- `glslc` only if you rebuild the edited shader: `shaders/static.frag` → `shaders/static.frag.spv`.
- A desktop GPU with SDL3 GPU support for the visual checks; the headless checks need no GPU.
- The default `project.manifest` contains the **Midori School** scenario with a linked
  environment layer, which is the reference content for manual checks.

## 1. Rebuild the shader and project

```sh
glslc shaders/static.frag -o shaders/static.frag.spv
dotnet build
```

The compiled `static.frag.spv` is copied by the existing `CopyShaders` MSBuild target.

## 2. Headless checks (primary validation)

```sh
dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~GltfTests|FullyQualifiedName~TextureCompressionTests|FullyQualifiedName~TextureCacheCleanupTests|FullyQualifiedName~AssetsTests|FullyQualifiedName~EnvironmentBatchTests|FullyQualifiedName~ZoneTests|FullyQualifiedName~FrameStatsTests"
```

Expected green coverage:

| Area | Assertion |
|---|---|
| glTF alpha parsing | Missing `alphaMode` defaults to `Opaque`; `"OPAQUE"`, `"MASK"`, `"BLEND"` map to their modes; missing cutoff defaults to 0.5; an unknown mode raises an error naming the material and value. |
| Alpha summary | `analyzeAlpha` returns `AlphaOpaque` for all-255, `AlphaBinary` for 0/255 with at least one 0, and `AlphaPartial` for any 1–254 (including an almost-opaque 250–251 texture); invalid pixel lengths raise. |
| Cache v3 | `PreparedTexture.Alpha` round-trips through the cache; v2/legacy entries miss and clean up; bad alpha codes are rejected; existing key/corruption/atomic-write behaviour is unchanged. |
| Classification | Every row of the `effectiveAlphaMode` table: declared `Opaque`/`Mask` unchanged; `Blend` + `BaseColor.W < 1` blends; `Blend` + `W = 1` + no/opaque texture is `Opaque`; `Blend` + `W = 1` + binary texture is `Mask`; `Blend` + `W = 1` + partial texture (including 250–251) is `Blend`; opaque glass names stay opaque. |
| Transparent split | Transparent submeshes are absent from opaque `Counts`, `InstanceCount` and opaque draw calls; `TransparentCount`/`TransparentDrawCalls`/`SubmittedTriangles` count them; a part with a mixed opaque+blend submesh range splits into both; mask submeshes remain opaque. |
| Ordering | `sortTransparent` orders far-to-near by squared camera distance, is stable on ties, and returns `true` only when the order changes; gather with two separated transparent instances orders them for a given camera and reverses when the camera moves to the other side; camera movement with unchanged membership only touches transparent state. |
| Culling / layers / reset | Frustum-culled and hidden-layer transparent instances are excluded from transparent count/draws/triangles; `reset`/environment switch clears transparent state and flags; opaque-only scenes return `false` on clean frames and allocate nothing; clean fixed-camera frames with transparency allocate nothing. |
| Stats/integration | `batch.DrawCalls` includes opaque groups plus transparent runs; `FrameStats` totals include them unchanged; existing opaque batch, culling, layer, zone and actor tests still pass. |

## 3. Manual visual checks — Midori School

Run the app:

```sh
dotnet run
```

The default project opens the Midori School scenario. Use the editor viewport/play to
visit the following:

1. **Factor-alpha glass (US1/SC-001)**: view panes using `glass01_1.001`,
   `glass01_1.005` and `Classroom window glass`. The interior/corridor/exterior behind
   each pane is visible through it, tinted by the glass colour, with specular highlights
   visible.
2. **Texture-alpha glass (US1/SC-001)**: view `glass01`, `door01` and `window01` surfaces
   (including mip levels at a distance). Clear/frosted/tinted areas follow the texture
   alpha and the surface colour comes from the texture.
3. **Near-opaque glass (clarification)**: `glass02` (texture alpha 250–251/255) blends at
   its authored ~98% opacity rather than behaving as a solid wall or disappearing.
4. **Opaque materials marked BLEND (US3/SC-003)**: view `corridor_wall02_1*`, `wall02_1`
   and `window01_1*` walls/frames. They remain solid and fully occlude glass, actors and
   scenery behind them; no glass bleeds through walls.
5. **Cutouts (US3/SC-003)**: view `fence01_1`, `fence01_1_net`, `glass01_2.001` and
   `glass01_1.004`. Transparent holes are crisp and transparent, solid parts are opaque
   and depth-correct, with no flicker/order dependence.
6. **Opaque glass names**: `glass01_1`, `glass01_1.002` and other OPAQUE glass-named
   materials stay solid as authored.
7. **Overlapping panes and actors (US2/SC-002)**: view through two glass panes at
   different depths. Orbit the camera a full turn, pass through/between panes, and view an
   actor behind and in front of glass. Confirm back-to-front compositing, no popping or
   flicker, actors visible through glass, actors in front occluding glass, and opaque walls
   hiding panes behind them.
8. **Editor/play/transitions (FR-007/FR-012)**: switch between editor and play, toggle the
   environment layer's visibility, move/rotate the layer, switch zones and return, and
   reload/re-enter the environment. Transparent geometry follows the layer transform and
   visibility and leaves no stale instances.
9. **Statistics (FR-010)**: open the editor's **Miscellaneous** panel. Draw calls and
   submitted triangles include transparent/cutout work; culling counts still show
   eligible/retained/culled parts/props/actors. Compare an opaque-only zone (or hide the
   environment layer) for unchanged opaque totals.
10. **Cache upgrade**: with a populated `FFS_TEXTURE_CACHE`, the first load after the
    change regenerates compressed entries once (v2 → v3); subsequent loads are warm hits.
    Corrupt/old entries still miss, clean up and regenerate.

## 4. Performance checks (SC-004 / SC-005)

- Run an opaque-only scene (or a zone with no blended materials) with a fixed camera for
  1000 frames in the editor/play: no visible change from the pre-change build, and the
  existing identical-frame/no-rebuild behaviour holds (headless allocation and return-value
  tests cover this).
- In Midori School, move the camera continuously: transparent instances re-order without
  opaque instance rebuilds; frame time on the same machine stays within 5% of the
  pre-change measurement, with no steady-state heap allocation from the transparent path.
- Compare fixed-camera screenshots of opaque-only scenes before and after the change: draw
  calls, submitted triangles and visible pixels match.

## 5. Expected failure/edge behaviour

- An asset with an unsupported `alphaMode` string fails to load with a diagnostic naming
  the asset and material/value; it does not silently render as opaque.
- Empty/hidden layers, culled transparent pieces, zone switches and asset release leave no
  stale transparent draw or retained item.
- Glass viewed from either side (double-sided static pipeline) renders without disappearing;
  MSAA edges remain smooth; colour matches the same material at full opacity when its
  alpha is 1.
- Actor cel shading/cutout rendering and the 2D UI layer are unchanged (no actor or UI
  material is converted to the blended static path).
