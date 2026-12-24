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

## Original trial availability (T001), superseded by [cast results](cast.md)

| Cast member | Source location / identity | Availability |
|---|---|---|
| Akane | `assets/actors/Akane/` checked-in fixture | Available |
| Rei | not present in repository | Unavailable — artist-prepared source required |
| Mari | not present in repository | Unavailable — artist-prepared source required |
| Natsuki | not present in repository | Unavailable — artist-prepared source required |
| Ren | not present in repository | Unavailable — artist-prepared source required |
| Shiraishi | not present in repository | Unavailable — artist-prepared source required |

## Benchmark matrix (T028/T029)

Measured 2026-12-24 on Intel Iris Xe Graphics (ADL GT2), Mesa 26.3.2-arch1.1, Intel Vulkan ICD only. Release net10.0 binaries, isolated 227d614 build and existing feature 107 Release assembly. Same FSI harness in each shader working directory. SDL offscreen 320×180, no presentation, submit and wait for device idle per frame. Both cel and outline enabled. Orthographic 6.4 × 3.6 m from (0,0.9,4) toward (0,0.9,0), actors centred at 1 m X intervals. Frozen initial pose, dt zero. Active assigns 0.8 divided by manual count to every manual slot. Idle leaves manual slots empty. Full uses Rei (38 manual, 19 automatic). Overlap repeats the eight Akane target sets sixteen times with distinct names.

Local harness under ~/Documents/Codex/morph-acceptance uses bench.py for fixture setup and bash run.sh old eight full overlap for timing. bench.fsx warms 60 frames then times 1,000 with Stopwatch including simulation, bone uploads, both draws and wait. Median averages central samples and p95 uses rank 950. These are isolated rendering costs. Whole-loop thread allocation was 88,000 bytes per cell including harness overhead. This does not isolate morph allocations.

Shared bytes are storage payloads from the loader. All instances verified the same GPU buffer handle. One geometry upload per loaded asset follows from Assets.loadActor, with zero additional morph buffers per instance. Weight uniforms per pass are 48 bytes old and 528 new. Instance bones use 13,120 bytes each for storage and transfer separately. Vulkan binding and copy measurements below verify the per-asset counts across all four cells.

| Build | Library | Instances | State | Median ms | p95 ms | Shared bytes | Extra morph storage per instance | Uploads per asset | Status |
|---|---|---:|---|---:|---:|---:|---:|---:|---|
| old `227d614` | eight-key Akane | 1 | idle | 0.85980 | 1.85020 | 5121280 | 0 | 1 | Timed |
| old `227d614` | eight-key Akane | 1 | active | 0.86985 | 1.83360 | 5121280 | 0 | 1 | Timed |
| old `227d614` | eight-key Akane | 6 | idle | 2.77005 | 4.67140 | 5121280 | 0 | 1 | Timed |
| old `227d614` | eight-key Akane | 6 | active | 2.89565 | 4.65540 | 5121280 | 0 | 1 | Timed |
| new 107 | eight-key Akane | 1 | idle | 0.64035 | 1.73100 | 755360 | 0 | 1 | Timed |
| new 107 | eight-key Akane | 1 | active | 0.53980 | 1.70550 | 755360 | 0 | 1 | Timed |
| new 107 | eight-key Akane | 6 | idle | 1.68290 | 2.49170 | 755360 | 0 | 1 | Timed |
| new 107 | eight-key Akane | 6 | active | 1.58365 | 3.38310 | 755360 | 0 | 1 | Timed |
| new 107 | full-library | 1 | idle | 1.08580 | 2.04230 | 1933120 | 0 | 1 | Timed |
| new 107 | full-library | 1 | active | 0.91875 | 2.00050 | 1933120 | 0 | 1 | Timed |
| new 107 | full-library | 6 | idle | 3.46845 | 5.13110 | 1933120 | 0 | 1 | Timed |
| new 107 | full-library | 6 | active | 4.30605 | 6.03610 | 1933120 | 0 | 1 | Timed |
| new 107 | 128-control overlap | 1 | idle | 0.53695 | 1.69640 | 10885280 | 0 | 1 | Timed |
| new 107 | 128-control overlap | 1 | active | 1.29650 | 3.63690 | 10885280 | 0 | 1 | Timed |
| new 107 | 128-control overlap | 6 | idle | 1.60175 | 2.39330 | 10885280 | 0 | 1 | Timed |
| new 107 | 128-control overlap | 6 | active | 6.74730 | 8.73480 | 10885280 | 0 | 1 | Timed |

## GPU capture record (T024)

Passed 2026-12-24 on the Intel device above. Local capture harness v1 used the Release engine with separate SPIR-V compiled from mesh.vert. Its only shader changes made the storage block writable and appended a diagnostic write after gl_Position. A process-local Vulkan layer enabled vertex stores and recorded indexed draws. SDL downloaded the results after submission and idle synchronization. No production shader was changed. Capture shader SPIR-V SHA-256 prefix a74ac22625ecc0dd32f5.

The T023 source terms for C0 through C127 were applied to vertices 0 and 1. Four unaffected support vertices formed two triangles indexed [0,2,3] and [1,4,5], base vertex zero. The padded seven-offset table occupies eight words. Each capture contains 24 records of 168 words indexed by vertex + 6 × outline + 12 × instance. Fields start at 0 (weights), 128 (metadata), 132 (clip), 136 (world), 139 (normal), 142 (width), 143 (X translation), 144 (bone matrix) and 160 (combined index).

The harness exercised ActorRender.simulate with playing false and true at dt=0, single-frame clips sampled at local frame 0, identity root and translations −1/+1 on X, cancelling the engine up-axis transform with its float32 inverse. The resulting Y/Z diagonal is 0.99999994. View-projection scales XYZ by 1/8192. Width is 0.001 on outline and 0 on cel. ActivePose supplied C0=1 and all manual lanes were 0.5. Reset switched to NeutralPose and cleared manual lanes in one update. The second instance remained neutral.

| Draw IDs, one-based within trace | Mode | First actor | Second actor |
|---|---|---|---|
| 1–8 | Preview | Active | Neutral |
| 9–16 | Preview | Reset | Neutral |
| 17–24 | Gameplay | Active | Neutral |
| 25–32 | Gameplay | Reset | Neutral |

Each group contains first actor outline then cel, followed by second actor outline then cel, two submeshes each. All 96 vertex records passed the independent CPU sum and projection check. Bone matrices stayed identical. All weight lanes matched, metadata was [128, activity, 8, 0], reset activity and all reset weights were zero and the second actor's outputs were unchanged. Worst component errors follow, with the same results in both modes. Tied zero errors use vertex 0.

| Actor state | Pass | World | Normal | Clip |
|---|---|---:|---:|---:|
| First active | Outline | 0 | 3.56e-15 (v2) | 1.10e-8 (v0) |
| First active | Cel | 0 | 3.56e-15 (v2) | 0 |
| First reset or second neutral | Outline | 0 | 3.56e-15 (v0) | 5.80e-15 (v0) |
| First reset or second neutral | Cel | 0 | 3.56e-15 (v0) | 0 |

## Vulkan allocation and upload measurements (T029)

Separate short replays of each timing setup recorded vkCreateBuffer, vkGetBufferMemoryRequirements, vkBindBufferMemory, vkAllocateMemory and vkCmdCopyBuffer. One storage binding and one full copy were observed per library across the one/six-instance and idle/active sequence. No extra deformation storage was allocated for additional instances. Transient upload staging is separate from the persistent storage below.

| Library | Bound bytes | Pool offset | Alignment | Full copies |
|---|---:|---:|---:|---:|
| Old eight | 5121280 | 12857344 | 64 | 1 |
| New eight | 755360 | 8215488 | 64 | 1 |
| Full Rei | 1933120 | 8734656 | 64 | 1 |
| 128 overlap | 10885280 | 12857344 | 64 | 1 |

The new eight-key binding uses 4,365,920 fewer bytes (85.25%). Each backing allocation was a 16 MiB shared pool. No reduction in pool size or physical resident memory is claimed. Frame timings above exclude the trace layer. Local evidence under ~/Documents/Codex/morph-acceptance/audit includes layer/audit.c, capture.fsx, gpu/a.vert, gpu/capture-*.bin, final.trace, {old,eight,full,overlap}.trace, verify.py and results.
