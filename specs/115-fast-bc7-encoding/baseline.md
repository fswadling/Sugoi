# Pre-change texture preparation baseline

**Feature**: `115-fast-bc7-encoding` | **Captured**: 2026-12-27

Captured with the pre-change build (F#/BCnEncoder.Net 2.2.1, Debug, 12-logical-core Linux x64
desktop, warm filesystem, fresh `FFS_TEXTURE_CACHE` per cold run) using the scripts in
`quickstart.md`. Cold timings are the median of three cold runs; the three run values are shown in
parentheses. The post-change comparison used the same machine and procedure.

## Cold timings (median of three cold runs)

| Target | Format / path | Median (ms) | Runs (ms) |
|---|---|---:|---|
| `SchoolPool/textures/034_floor01_2.png` (Display, 2048²) | Bc7Srgb | 18,451 | 18,451 / 16,371 / 19,567 |
| `SchoolPool/textures/028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png` (Display, 2048², alpha) | Bc7Srgb | 20,781 | 20,503 / 20,781 / 22,571 |
| `SchoolPool/textures/070_towel01_NRM.png` (Normal, 2048², eligible) | Bc5Linear | 921 | 1,122 / 901 / 921 |
| `PlayerApartment/textures/073_M_window_frames_BaseMap.png` (Display, 2048²) | Bc7Srgb | 16,359 | 15,375 / 17,223 / 16,359 |
| `assets/skies/SummerCity.png` (Display, 4096×2048) | Bc7Srgb | 126,813 | 120,125 / 126,813 / 127,804 |
| `SchoolPool` environment (75 textures, cold cache) | mixed | 680,843 wall | 752,224 / 680,843 / 632,924 |
| Bypass path: `PlayerApartment/textures/045_T_plaster_wall_Normal.png` (ineligible normal) | Rgba8Linear, `Some ExtraChannels` | 404 | 417 / 400 / 404 |
| Cache hit: `034_floor01_2.png` (same cache directory) | Bc7Srgb | 9 | 9 / 9 / 9 |

## Decoded quality (level 0 vs decoded source; identical across all three runs)

| Texture | Format | RGB PSNR (dB) | Max alpha error (LSB) |
|---|---|---:|---:|
| `034_floor01_2.png` | Bc7Srgb | 42.92 | 0 |
| `028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png` | Bc7Srgb | 49.53 | 41 (cutout edge) |
| `070_towel01_NRM.png` | Bc5Linear | 4.98 (R/G only preserved; B=0, A=255) | 0 |
| `073_M_window_frames_BaseMap.png` | Bc7Srgb | 55.60 | 0 |
| `SummerCity.png` | Bc7Srgb | 43.10 | 2 |

## Existing fidelity checks

`DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~TextureFidelity"`:
**3 passed, 0 failed** (BC7 cutout ≤1%, BC5 normals ≥95% within 5°, eligibility rejection cases).

## Post-change acceptance targets

- Reference 2048² display cold preparation ≤2,000 ms and ≥10× faster than the baseline medians
  above (18,451 / 20,781 / 16,359 ms).
- `SummerCity.png` 4096×2048 cold preparation completes with full 13-level chain, in ≤2,000 ms and
  ≥10× faster than the 126,813 ms median baseline (SC-001 "same holds for a set of at least five
  representative textures").
- `SchoolPool` environment cold wall ≥90% below 680,843 ms (target ≤68,084 ms).
- BC5, bypass and cache-hit within 5% of baseline (BC5 expected much faster).
- Per reference texture: RGB PSNR no more than 0.5 dB below baseline; opaque/constant-alpha channel
  error ≤1 LSB; existing cutout/normal thresholds pass; BC7 cutout visible mask within 1%.
