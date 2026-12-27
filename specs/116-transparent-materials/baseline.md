# Baseline: Alpha transparency for static materials

**Feature**: `116-transparent-materials` | **Captured**: 2026-12-27

## Headless regression baseline

- Toolchain: .NET SDK 11.0.101, tests run with `DOTNET_ROLL_FORWARD=Major`.
- Existing suite at implementation start: **989 tests**, **988 passed**, **1 pre-existing
  unrelated failure**:
  - `GameplayStateTests.supplied classroom and school grounds install as two ordered
    layers with 348 plus 458 owned parts` expects 348 Classroom parts; the local
    `assets/environments/Classroom/Classroom.gltf` currently yields 238 parts. The
    transparency work does not touch glTF part counting; the failure is retained as a
    pre-existing asset/test mismatch.
- Featurized headless filter after implementation (Gltf, TextureCompression,
  TextureCacheCleanup, Assets, EnvironmentBatch, Zone, FrameStats): **186 passed, 0
  failed**.

## GPU / visual baseline

The reference desktop GPU measurements and fixed-camera captures required by
`quickstart.md` §3–§4 (Midori School frame time, opaque-only draw calls/submitted
triangles/pixels, fixed-camera screenshots) were **not captured by the headless
implementation runner**. Capture them on the reference desktop before final acceptance:

1. Build the pre-change commit (or stash this feature) and run `dotnet run`.
2. Open the default **Midori School** scenario.
3. Record the editor Miscellaneous readout (draw calls, submitted triangles, parts/props
   counts) and frame time for an opaque-only zone and for Midori School with a fixed
   camera.
4. Save fixed-camera captures of opaque-only and glass views for the before/after
   comparison in `specs/116-transparent-materials/quickstart.md` §4.

Until these are recorded, `T027` and `T030` remain manual validation tasks.
