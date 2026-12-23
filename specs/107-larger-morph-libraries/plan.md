# Implementation Plan: Larger Morph Libraries

**Branch** — main · **Feature** — 107-larger-morph-libraries · **Date** — 2026-12-23 · [Specification](spec.md)

## Summary
Support 128 concurrent logical controls per actor asset. Retain the existing sidecars, verified groups and ownership rules. Select usable manual keys by default, share sparse geometry and expose live filtering. Validate the full pipeline before replacing any production data.

## Technical Context
- F# on .NET 10, Python 3 and Blender 5.1, GLSL compiled by glslc. Existing Prime, SDL3 GPU, ImGui and IQM interfaces. No new runtime dependencies.
- Desktop editor and gameplay on existing platforms. Linux development host. Existing actor manifests, IQM and v1/v2 morph companions. Trial files outside production roots.
- xUnit, Python unittest, background Blender fixtures, real GPU captures and timed Release runs. Check the SC-001 boundary set and rejected 129. Test six cast members and 1,000 warmed frames per measurement. Reserve named target hardware, driver, resolution and sync mode in T028 before T029.
- Shared memory proportional to vertices plus affected pairs. Zero recurring playback allocations. Maintain the binding count, automatic prefix, independent actor state and eight skeletal slots. No permanent fit baking or production replacement.

## Constitution Check
| Principle | Before research | After design |
|---|---|---|
| Minimalism | Extend current pipeline | Pass, one sparse layout and existing formats |
| Fail loudly | Reject invalid companions | Pass, validate before publish or upload and isolate failures |
| Spec first | Three answers recorded | Pass, FR-001 through FR-009 traced in tasks |
| Data orientation | Separate library and actor | Pass, contiguous per-vertex records and indexed weights |
| Minimise GC pressure | Reuse playback state | Pass by design, allocation test required |

Narrative history and rules are unaffected. Preserve cue atomicity. No exceptions.

## Project Structure
### Documentation (this feature)
Phase 0 [research](research.md) records decisions. Phase 1 defines the [data model](data-model.md), [interfaces](contracts/morph-library.md) and [validation](quickstart.md). Phase 2 uses [tasks](tasks.md).

### Source Code (repository root)
1. Capture the old baseline before changing shared formats. Build boundary fixtures under tools/tests and test.
2. Change world/ActorAsset.fs and world/Assets.fs together with render/Gpu.fs, world/Actor.fs, world/ActorRender.fs and shaders/mesh.vert plus its compiled binary. Keep eight enabled until producers and consumers agree. Validate the new path at eight before raising the cap.
3. Migrate the grouped capacity check and allowance message in tools/iqm_export_with_morphs.py. Use evaluated position and corner-normal changes for both manual-only and animated exports. Preserve named empty candidates through selection in tools/morphs_to_sugoi.py. Enforce v1 structural checks and v2 identity checks and update editor/Inspector.fs. Check editor/CueEditor.fs and state/CueEngine.fs ownership.
4. Use the [GPU capture procedure](quickstart.md#gpu-capture) to compare both vertex passes against an independent reference for two clips with identical poses and different correction tracks, then collect six trial exports from the prepared cast sources (Akane, Rei, Mari, Natsuki, Ren and Shiraishi) and benchmark evidence. Document the user workflow and retain feature 106 visual acceptance separately.

## Complexity Tracking
No constitutional exceptions. Sparse storage adds one count pass and one fill pass over the ranges plus an offset prefix sum to remove dense copies. The 528-byte draw payload carries the shared record base in metadata.z as an unsigned word offset. This avoids another binding and avoids rounding large offsets through a float.
