# Benchmarks and baseline

## Baseline (T001)

- Baseline revision: `227d614fffc07a56b695b1b8b77af086e2e2e7e9` (`227d614`).
- Baseline original shader: `shaders/mesh.vert` SHA-256 `d5e60a0dfa851aea84c3dcebd52e1d38401543bb6a2ca3ed9d87f31fc228af7b`.
- Current rebuilt shader: `shaders/mesh.vert` SHA-256 `64760cb420343fa3aab5ca2c387356141057462554c45fc189b65360a0c53e34`; compiled `shaders/mesh.vert.spv` SHA-256 `9b417c189b55d93a4368cb28b70423a544c5e8ccbc834e1c8e291989e7ce1c8`.
- Checked-in Akane fixture identities:
  - `assets/actors/Akane/Akane.iqm` — SHA-256 `c2c89533ea3cf0b1362181a951ba5b7aa365e7ee94077c680eac11024cc52041`, 2,301,056 bytes.
  - `assets/actors/Akane/akane.manifest` — SHA-256 `5939e8056d3a9ad001f48a5afad49997b86c376347829ec9fc4508894aa8c0c0`, 2,083 bytes.
  - `assets/actors/Akane/akane.morphs` — SHA-256 `d9b5ab9271ff4bff3a6c9c23166bc423d98ee528daeb4a60e0545eb2037ebdb1`, 5,503 bytes.
  - `assets/actors/Akane/akane.morphs.bin` — SHA-256 `179034e3e1af133ea745bc31b299f3ae210919ba8f388a44de5f80b068eeb633`, 364,476 bytes.
- Dense eight-control Akane baseline: 20,005 vertices × 8 controls × 8 floats × 4 bytes = 5,121,280 bytes.
- Dense 128-control Akane equivalent: 81,940,480 bytes.
- Isolated baseline build locations: keep revision `227d614` in a separate worktree/build output directory (`/tmp/sugoi107-baseline/`) with its original `shaders/mesh.vert.spv`; current build output is `bin/Release/net10.0/`.

## Six trial sources (T001)

| Cast member | Source location / identity | Availability |
|---|---|---|
| Akane | `assets/actors/Akane/` checked-in fixture | Available |
| Rei | not present in repository | Unavailable — artist-prepared source required |
| Mari | not present in repository | Unavailable — artist-prepared source required |
| Natsuki | not present in repository | Unavailable — artist-prepared source required |
| Ren | not present in repository | Unavailable — artist-prepared source required |
| Shiraishi | not present in repository | Unavailable — artist-prepared source required |

## Benchmark matrix (T028/T029)

Fixed hardware, driver, release settings, resolution, camera, pose sequence and sync mode are recorded here before measurement. Warm up, then collect at least 1,000 measured frames per cell.

| Build | Library | Instances | State | Median ms | p95 ms | Shared GBytes | Instance GBytes | Uploads | Status |
|---|---|---|---|---|---|---|---|---|---|
| old `227d614` | eight-key Akane | 1 | idle | — | — | — | — | — | Pending |
| old `227d614` | eight-key Akane | 1 | active | — | — | — | — | — | Pending |
| old `227d614` | eight-key Akane | 6 | idle | — | — | — | — | — | Pending |
| old `227d614` | eight-key Akane | 6 | active | — | — | — | — | — | Pending |
| new 107 | eight-key Akane | 1 | idle | — | — | — | — | — | Pending |
| new 107 | eight-key Akane | 1 | active | — | — | — | — | — | Pending |
| new 107 | eight-key Akane | 6 | idle | — | — | — | — | — | Pending |
| new 107 | eight-key Akane | 6 | active | — | — | — | — | — | Pending |
| new 107 | full-library | 1 | idle | — | — | — | — | — | Pending |
| new 107 | full-library | 1 | active | — | — | — | — | — | Pending |
| new 107 | full-library | 6 | idle | — | — | — | — | — | Pending |
| new 107 | full-library | 6 | active | — | — | — | — | — | Pending |
| new 107 | 128-control overlap | 1 | idle | — | — | — | — | — | Pending |
| new 107 | 128-control overlap | 1 | active | — | — | — | — | — | Pending |
| new 107 | 128-control overlap | 6 | idle | — | — | — | — | — | Pending |
| new 107 | 128-control overlap | 6 | active | — | — | — | — | — | Pending |

## GPU capture record (T024)

Pending: requires target hardware and RenderDoc or equivalent post-vertex capture. Record tool version, build, fixture identity, transforms, pose, clip time, expected control order, event IDs, uniforms, post-vertex outputs and maximum absolute errors (≤ 0.0001) per pass/instance. Missing outputs leave T024 pending.

## Measurement notes

Keep capture overhead out of timing. Report actual graphics allocations separately from estimated bytes. Mark unavailable hardware or cast measurements pending; do not infer target performance from calculated sizes.
