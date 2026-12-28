# Validation: Per-material backface culling

**Feature**: [spec.md](./spec.md) | **Plan**: [plan.md](./plan.md)

Status recorded 2026-12-28. Items marked pending require the interactive SDL_gpu viewport, the
author's sign-off, or the maintained Blender sources/assets.

## Automated validation

- `DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --logger "console;verbosity=minimal"`
  - **Passed: 1090, Failed: 0, Skipped: 0** (including the new parser, material propagation,
    facing/grouping, transparent split-facing, and both-sides picking tests).
- `DOTNET_ROLL_FORWARD=Major dotnet build -c Release --nologo`
  - **Success** (`bin/Release/net10.0/Sugoi.dll`).

Covered headlessly:

- `Gltf.Material.DoubleSided` parses absent/true/false and rejects non-boolean values with the
  path, material index, material name and raw value.
- An invalid `doubleSided` fails only its asset with the asset id and material identity; a valid
  neighbour still loads.
- `Texture.defaultMaterial` is single-sided and `Gltf.Material.DoubleSided` reaches
  `Texture.Material` through `Texture.makeMaterial`.
- `EnvironmentBatch.reversesOrientation` detects negative-determinant, twice-mirrored and
  collapsed matrices.
- Single-sided materials split normal/mirrored groups; double-sided materials stay in one
  unmirrored group; mirrored, collapsed and ordinary instances of one mesh keep independent
  facing; transparent normal/mirrored instances stay back-to-front sorted in separate runs.
- A single-sided surface is pickable from both sides with the same entity hit.

## Non-school asset audit (T027)

Checked every glTF under `assets/` (10 environment exports and 3 prop exports with materials;
`Island.gltf` has no materials). Every material declares `doubleSided: true` explicitly; **zero
omitted declarations** were found, so the new single-sided default does not change any existing
non-school asset. The school exports and props are unchanged by this feature so far.

## School rollout baseline (T018)

`specs/119-material-backface-culling/school-decisions.csv` was generated from the 409-row audit,
reconciled against the current exports by asset and material name:

- 122 candidates (`Test single-sided`) recorded with blank disposition and `pending candidate
  review` reason, awaiting T019 geometry/accessible-view review.
- 57 mixed-use and 230 other review entries recorded as `keep-double-sided`.
- Export paths and the audit index are recorded for every row; `Source` paths await approval/rollout.
- Current exports all declare every material `doubleSided: true` (409 school material entries).
- Reconciliation check passed: all 409 audit rows match the current export material indices and
  names, every listed affected object exists in its export's node graph, and no audit drift was
  found. Accessible-view verification and candidate dispositions remain pending.

## Pending acceptance items

- T013 / T017 / T029: interactive quickstart checks (winding/front-panel convention, panel
  visibility, malformed asset diagnostic in the UI, opaque/cutout/blend appearance, layer
  unload/reload cycles, actors/interface unchanged).
- T019: candidate geometry checks and accessible-view verification for the 122 candidates.
- T020: author sign-off of the approved set in `school-signoff.md`.
- T021–T025: Blender source changes, re-export, fresh reload verification, controlled rejection
  and matched timing evidence (library/gym/courtyard), and deferred-entry report.

`SubmittedTriangles` remains the literal submitted triangle count; rejection and frame-time
evidence will be recorded here when T024/T029 complete.

## School model rollout update — 2026-12-28

This supersedes the pending model status above. The author requested the candidate rollout. See [scope](school-signoff.md) and [material decisions](school-decisions.csv).

- Reproduced the audit exactly. The 122 selected materials passed closed-surface, winding and opacity checks. Across 85,155 sampled exterior first hits on isolated candidate geometry, none showed a back face first.
- The fitted sources in the decision record were reopened with their original objects, material assignments and packed images. Both Classroom.blend and Classroom-Layer.blend were updated. MidoriPool and Gymnasium-Layer are the fitted sources. Preview geometry stays excluded.
- Re-exported the material settings from Blender and verified the object memberships. The final build uses the existing compiled geometry and texture bindings. The installed glTFs differ from the baseline only in the 122 approved sidedness flags. All 287 remaining declarations are true.
- Matched Blender Workbench views of candidate objects in all eight assets showed unchanged pixel coverage. These tests do not establish the in-engine winding convention.
- Sugoi parsed the installed material counts. Headless tests using the live scenario settings and resident model fixtures passed two unload/reload cycles per proximity layer and the pool access and collision checks.
- Full interactive editor/play checks, picking comparisons, GPU rejection and matched timing remain pending. VerifiedAfterExport stays false pending that interactive verification.
