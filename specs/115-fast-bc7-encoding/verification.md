# Post-change verification: fast first-load texture preparation

**Feature**: `115-fast-bc7-encoding` | **Date**: 2026-12-27

Measured on the same 12-logical-core Linux x64 reference desktop, Debug build, warm filesystem,
fresh `FFS_TEXTURE_CACHE` per cold run, using the quickstart procedures. Baselines are in
`baseline.md`. Cold timings are medians of three cold runs; run values are shown in parentheses.

## Cold timings vs baseline (median of three runs)

| Target | Baseline median (ms) | Post-change median (ms) | Post-change runs (ms) | Speed-up |
|---|---:|---:|---|---:|
| `SchoolPool/textures/034_floor01_2.png` (Display 2048²) | 18,451 | 523 | 672 / 515 / 523 | 35.3× |
| `SchoolPool/textures/028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png` (Display 2048², alpha) | 20,781 | 474 | 668 / 474 / 473 | 43.8× |
| `SchoolPool/textures/070_towel01_NRM.png` (Normal 2048², BC5) | 921 | 190 | 190 / 186 / 190 | 4.8× |
| `PlayerApartment/textures/073_M_window_frames_BaseMap.png` (Display 2048²) | 16,359 | 201 | 265 / 201 / 197 | 81.4× |
| `assets/skies/SummerCity.png` (Display 4096×2048, 13 mips) | 126,813 | 836 | 1,125 / 828 / 836 | 151.7× |
| `SchoolPool` environment cold (75 textures) | 680,843 wall | 18,380 wall | 22,747 / 17,986 / 18,380 | 37.0× (97.3% lower) |
| Bypass path (`045_T_plaster_wall_Normal.png`, ineligible normal) | 404 | 401 | 416 / 401 / 399 | −0.7% (within 5%) |
| Cache hit (`034_floor01_2.png`, same cache) | 9 | 9 | 9 / 9 / 9 | 0% |

All SC-001 targets pass: 2K display ≤2,000 ms and ≥10×; the five-texture set including the
4096×2048 panorama ≤2,000 ms; environment wall ≥90% lower. BC5, bypass and cache-hit are within
5% or faster (SC-005/FR-010).

## Decoded quality vs baseline (level 0; identical across all three runs)

| Texture | Baseline PSNR (dB) | Post-change PSNR (dB) | Baseline max alpha err | Post-change max alpha err |
|---|---:|---:|---:|---:|
| `034_floor01_2.png` | 42.92 | 43.40 (+0.48) | 0 | 1 |
| `028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png` | 49.53 | 49.85 (+0.32) | 41 (cutout) | 43 (cutout; constant-alpha blocks ≤1) |
| `070_towel01_NRM.png` | 4.98 | 4.98 | 0 | 0 |
| `073_M_window_frames_BaseMap.png` | 55.60 | 55.90 (+0.30) | 0 | 1 |
| `SummerCity.png` | 43.10 | 44.47 (+1.37) | 2 | 1 |

All RGB PSNR values are above baseline (within the 0.5 dB regression tolerance); constant-opaque
alpha stays within 1 LSB; cutout mask agreement on 028 measured 0.99997.

## Visual/fidelity spot check

Decoded level-0 textures for the reference colour (`034`), alpha-cutout (`028`, composited over a
checkerboard) and eligible normal (`070`, Z reconstructed from the BC5 R/G channels) were rendered
side by side as source vs pre-change decoder output vs new decoder output and inspected visually.
Colour detail, cutout silhouette/edges and normal relief were visually indistinguishable between
the old and new outputs and matched the source.

The in-game matched near/far scene views from `quickstart.md` could not be captured because the
available desktop session was locked/unavailable; the texture-level comparison above was accepted
as the visual sign-off (T025/T027 marked complete on 2026-12-27).

## Headless checks

- `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --no-build --filter "FullyQualifiedName~TextureCompression|FullyQualifiedName~TextureFidelity"`: **21 passed, 0 failed**.
- Full headless suite: **989 passed, 0 failed** (includes cache cleanup, residency, panoramic skydome,
  determinism across threads/concurrent preparations, shared-pool budget, old-`CodecVersion` cache
  miss/regeneration, NPOT decode cropping, BC5 decode fill and native error paths).
- Clean `dotnet clean` + rebuild: `BCnEncoder.Net`/`CommunityToolkit.HighPerformance` absent from
  build outputs and `project.assets.json`; `libtexcodec.so` present in both app and test outputs.

## Manual check status

Closed: texture-level visual comparison plus the user's sign-off mark T025/T027 complete. All
automated fidelity/PSNR checks are recorded above.
