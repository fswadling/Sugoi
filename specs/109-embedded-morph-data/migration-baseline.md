# Migration baseline and verification

Captured before running the one-time sidecar migration on 2026-12-24. The
pre-migration IQM, `.morphs`, `.morphs.bin` and manifest copies are preserved
outside the working tree at `/tmp/sugoi-109-baseline/actors/{Akane,Shinji,Natsuki,Rei}`.
The current assets under `assets/actors/` are the migrated embedded models.

## Pre-migration file hashes

| Actor | IQM SHA-256 | `.morphs` SHA-256 | `.morphs.bin` SHA-256 | manifest SHA-256 |
|---|---|---|---|---|
| Akane (v1 manual) | `c2c89533ea3cf0b1362181a951ba5b7aa365e7ee94077c680eac11024cc52041` | `d9b5ab9271ff4bff3a6c9c23166bc423d98ee528daeb4a60e0545eb2037ebdb1` | `179034e3e1af133ea745bc31b299f3ae210919ba8f388a44de5f80b068eeb633` | `5939e8056d3a9ad001f48a5afad49997b86c376347829ec9fc4508894aa8c0c0` |
| Shinji (v1 manual) | `ef8e68362e3d0968b43e51d33333c20c9df7e46003a9a6af089d4457b932b15e` | `048473a9d12e55d4462b65ff8026e3a03f126f5c13f0e532a09384f9cd4cd97d` | `0e4059fca620bad50377157137db22ac8dc2c06f8199b8ccc383715629139907` | `c5051cbc0763b78a9cc593201efb8dd3c4fb36835cba0f83c01af603c734f9da` |
| Natsuki (v2 animated) | `04767df2201ebcbebad402bdee7b7cdb8d8279a58a1a0378abe1978ff0deba33` | `aa6a659c39d14cbef67337cfc3680ab3fd2d65f5e4ebbb21474725250de51e7c` | `c8ca9ebaa9b3f387f0e65cb88b5a9e44532f11540fb26406f5dbc455c6d06f2f` | `d4788c74886e8818d0dbe162b4b317836fd155ffff564ce3beb8254a3451c427` |
| Rei (v2 animated) | `6691a60f4f05e3ebd9f83da954fcbf6cb4bb1040b959ce3c738733a9f1196301` | `d1fdbb56a2278cf241c5f3afdd288e50635e6534a33564d5d7944060be27cd89` | `567e0bfb2d2c1eb9b4db43db7b2990871a187f1e5efd55e63502c58a8a5ebf17` | `d2fe326882c97ad4ba911e2237fa8cbb7b9ff5283ec571cc06b6c653b216af47` |

## Migrated result

| Actor | Controls | Automatic | Manual | Clips | Samples | SUGM payload bytes | SUGM payload SHA-256 |
|---|---|---|---|---|---|---|---|
| Akane | 8 | 0 | 8 | 2 | 0 | 755584 | `f37ba9b9ac05d00640e31b5efb109555cfa56854851ed0d3e810e8775ff0fb34` |
| Shinji | 8 | 0 | 8 | 5 | 0 | 1041552 | `1147547564054e7f58e0cb158f710593c71924e04603d2b88e2cd87db051bc5a` |
| Natsuki | 57 | 1 | 56 | 51 | 6664 | 4042544 | `1e699fce8b7ffd6c71ed9873540e719677d0a616209de2f9c95dd89707c49e29` |
| Rei | 57 | 19 | 38 | 34 | 83619 | 2268988 | `f6d12d06e555bc896c3fb43964b487d4d2c190052dea9d10a35f6966fc05b5b3` |

Packed geometry and sample block hashes (payload-relative) confirm the
deformation and track bytes are unchanged:

| Actor | Geometry bytes | Geometry SHA-256 | Sample floats | Sample SHA-256 |
|---|---|---|---|---|
| Akane | 755360 | `e87fe448f102e401d45d03fe230cb9e71f774e6e73a485ca629f7037cee679dd` | 0 | n/a |
| Shinji | 1041296 | `b845289b43f454fd4e574448bc3f3321e6a4499870d6de8e000b98b3029f27da` | 0 | n/a |
| Natsuki | 4014352 | `81eaa757531dcc790745961490b90ebb9547b0ef3aac2156c0d227f0ac9a6c12` | 6664 | `60edbb5b189c555255f3d34f45879dd3d82dfb42baf99025e1e8c1de8d0d6efb` |
| Rei | 1933120 | `a68c6c4b63adca045473517c7e5bb71fc84ee7c25305d87156869223707de762` | 83619 | `e9e718c74277c7400e40c4fbbf1b11d6ef3450c20e3f463e7ebd42f151914261` |

## Control names and order

Automatic controls are the first `AutomaticCount` entries; the remainder are
manual controls. Insertion order is preserved.

### Akane

Automatic (0): none

Manual (8): `Fcl_ALL_Neutral`, `Fcl_ALL_Joy`, `Fcl_ALL_Angry`, `Fcl_ALL_Sorrow`, `Fcl_ALL_Surprised`, `Fcl_ALL_Fun`, `Fcl_EYE_Close`, `Fcl_MTH_A`

### Shinji

Automatic (0): none

Manual (8): `Fcl_ALL_Neutral`, `Fcl_ALL_Joy`, `Fcl_ALL_Angry`, `Fcl_ALL_Sorrow`, `Fcl_ALL_Surprised`, `Fcl_ALL_Fun`, `Fcl_EYE_Close`, `Fcl_MTH_A`

### Natsuki

Automatic (1): `Seated drape`

Manual (56): `Fcl_ALL_Angry`, `Fcl_ALL_Fun`, `Fcl_ALL_Joy`, `Fcl_ALL_Neutral`, `Fcl_ALL_Sorrow`, `Fcl_ALL_Surprised`, `Fcl_BRW_Angry`, `Fcl_BRW_Fun`, `Fcl_BRW_Joy`, `Fcl_BRW_Sorrow`, `Fcl_BRW_Surprised`, `Fcl_EYE_Angry`, `Fcl_EYE_Close`, `Fcl_EYE_Close_L`, `Fcl_EYE_Close_R`, `Fcl_EYE_Fun`, `Fcl_EYE_Highlight_Hide`, `Fcl_EYE_Iris_Hide`, `Fcl_EYE_Joy`, `Fcl_EYE_Joy_L`, `Fcl_EYE_Joy_R`, `Fcl_EYE_Sorrow`, `Fcl_EYE_Spread`, `Fcl_EYE_Surprised`, `Fcl_HA_Fung1`, `Fcl_HA_Fung1_Low`, `Fcl_HA_Fung1_Up`, `Fcl_HA_Fung2`, `Fcl_HA_Fung2_Low`, `Fcl_HA_Fung2_Up`, `Fcl_HA_Fung3`, `Fcl_HA_Fung3_Low`, `Fcl_HA_Fung3_Up`, `Fcl_HA_Hide`, `Fcl_HA_Short`, `Fcl_HA_Short_Low`, `Fcl_HA_Short_Up`, `Fcl_MTH_A`, `Fcl_MTH_Angry`, `Fcl_MTH_Close`, `Fcl_MTH_Down`, `Fcl_MTH_E`, `Fcl_MTH_Fun`, `Fcl_MTH_I`, `Fcl_MTH_Joy`, `Fcl_MTH_Large`, `Fcl_MTH_Neutral`, `Fcl_MTH_O`, `Fcl_MTH_SkinFung`, `Fcl_MTH_SkinFung_L`, `Fcl_MTH_SkinFung_R`, `Fcl_MTH_Small`, `Fcl_MTH_Sorrow`, `Fcl_MTH_Surprised`, `Fcl_MTH_U`, `Fcl_MTH_Up`

### Rei

Automatic (19): `Seated drape`, `Fcl_BRW_Angry`, `Fcl_BRW_Fun`, `Fcl_BRW_Joy`, `Fcl_BRW_Sorrow`, `Fcl_BRW_Surprised`, `Fcl_EYE_Angry`, `Fcl_EYE_Close`, `Fcl_EYE_Fun`, `Fcl_EYE_Sorrow`, `Fcl_EYE_Surprised`, `Fcl_MTH_Angry`, `Fcl_MTH_Down`, `Fcl_MTH_Fun`, `Fcl_MTH_Joy`, `Fcl_MTH_Small`, `Fcl_MTH_Sorrow`, `Fcl_MTH_Surprised`, `Fcl_MTH_Up`

Manual (38): `Fcl_ALL_Angry`, `Fcl_ALL_Fun`, `Fcl_ALL_Joy`, `Fcl_ALL_Neutral`, `Fcl_ALL_Sorrow`, `Fcl_ALL_Surprised`, `Fcl_EYE_Close_L`, `Fcl_EYE_Close_R`, `Fcl_EYE_Highlight_Hide`, `Fcl_EYE_Iris_Hide`, `Fcl_EYE_Joy`, `Fcl_EYE_Joy_L`, `Fcl_EYE_Joy_R`, `Fcl_EYE_Spread`, `Fcl_HA_Fung1`, `Fcl_HA_Fung1_Low`, `Fcl_HA_Fung1_Up`, `Fcl_HA_Fung2`, `Fcl_HA_Fung2_Low`, `Fcl_HA_Fung2_Up`, `Fcl_HA_Fung3`, `Fcl_HA_Fung3_Low`, `Fcl_HA_Fung3_Up`, `Fcl_HA_Hide`, `Fcl_HA_Short`, `Fcl_HA_Short_Low`, `Fcl_HA_Short_Up`, `Fcl_MTH_A`, `Fcl_MTH_Close`, `Fcl_MTH_E`, `Fcl_MTH_I`, `Fcl_MTH_Large`, `Fcl_MTH_Neutral`, `Fcl_MTH_O`, `Fcl_MTH_SkinFung`, `Fcl_MTH_SkinFung_L`, `Fcl_MTH_SkinFung_R`, `Fcl_MTH_U`

## Sample-frame weights

- **Akane / Shinji** are v1 manual libraries: `automaticCount == 0`,
  `samplesCount == 0`, and every clip record stores `{sampleOffset = samplesOffset,
  sampleCount = 0}` with a 16-byte aligned empty sample block.
- **Natsuki** has one automatic control over 51 clips. Representative clips:
  - `Natsuki | SitDown` (72 frames, 72 samples) starts at frame 0 with `0.0`.
  - `Natsuki | SitIdle` (97 frames, 97 samples) starts at frame 0 with `1.0`.
  - `Natsuki | StandUp` (72 frames, 72 samples) starts at frame 0 with `1.0`.
  - All 6,664 weights are finite and in `[0, 1]`.
- **Rei** has 19 automatic controls over 34 clips. Representative clips:
  - `Idle` (97 frames, 1,843 = 19 * 97 samples) starts with the first four
    automatic weights `0.0, 0.0, 0.0, 0.0`.
  - `SitDown` (72 frames, 1,368 = 19 * 72 samples) starts `0.0, 0.0, 0.0, 0.0`.
  - `SitIdle` (97 frames, 1,843 samples) starts `1.0, 0.0, 0.0, 0.0`.
  - `StandUp` (72 frames, 1,368 samples) starts `1.0, 0.0, 0.0, 0.0`.
  - All 83,619 weights are finite and in `[0, 1]`.

## Comparison evidence

For every actor, the migrated model was compared with the pre-migration pair
using the temporary migration validator and an independent `SUGM` parser:

- The embedded payload is byte-for-byte equal to the payload rebuilt from the
  baseline IQM, `.morphs` and `.morphs.bin`, so control names, order,
  automatic/manual split, packed geometry (including zero-pair omission and
  normal-only retention) and every clip's sample block match exactly.
- The base IQM bytes are unchanged except for the extension bookkeeping fields
  (`filesize`, `num_extensions`, `ofs_extensions`); geometry, skeleton and
  animation tables are identical.
- Each manifest retains every previous field (`Id`, `Name`, `Model`,
  `Portraits`, `Textures`, `Sway`) with `Morphs` removed.
- `.morphs` and `.morphs.bin` are absent from every actor directory.
- Appearance and rendering were not captured interactively in this headless
  environment; identity of the base model bytes, packed deformation bytes and
  automatic weights is the recorded equivalence evidence. The interactive
  smoke check in `quickstart.md` remains the visual confirmation step.
- The temporary migration tool validated each source pair before a staged atomic
  publish (leaving the model, manifest and sidecars untouched on failure); its
  validation shares the shared converter path, whose stale-input preservation is
  covered by `tools/tests/test_morphs.py`. The temporary tool and its dedicated
  test harness were deleted with the legacy sidecar code after this migration.
