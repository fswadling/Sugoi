# Validation · Spec 123

## Baseline (T001)

- Revision: `18d41ffed0d89c1705d5349d69fdfdf8928ce420` (`18d41ff`)
- .NET SDK: `11.0.101`, rolled forward to `net10.0`
- glslc: `2026.5`; SPIRV-Tools `v2026.5`
- `dotnet build Sugoi.fsproj -nologo`: Build succeeded, 0 warnings, 0 errors.
- `dotnet test test/Sugoi.Tests.fsproj --nologo --no-restore`: Passed, 1196 passed, 0 failed, 0 skipped (~7 s).

Reference checkout for visual comparisons: a separate worktree at `18d41ff` must be kept so old and new manifests never cross-load.

## Baseline evidence

- T002 visual reference: see [visual-baseline.md](visual-baseline.md). The interactive image capture itself is **pending**; this environment has no display/SDL3 GPU session.
- T003 fade multiset: `test/fixtures/midori-fades.txt` — 197 lines (1 header + 196 tab-separated tuples) extracted from the four
  `Panes` blocks (Midori School 161, Art Room 1, Classroom 32, School Library 2).

## Implementation evidence

### Build and tests

```sh
export DOTNET_ROLL_FORWARD=Major
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
```

Result: `Sugoi` and `Sugoi.Tests` build clean; full suite **1235 passed, 0 failed, 0 skipped** (~11 s).
This includes the surface/format-6, resolver/batch/zone/selection/actor tests and the existing
allocation assertions (`EnvironmentBatchTests.a clean gather allocates nothing`,
`...warmed camera motion keeps fade parameters unchanged and allocates nothing over 600 frames`,
`...clean camera membership reuse allocates nothing and uploads nothing`, and the zone/motion tests).

### Shader compilation and SPIR-V checks

Compiled all affected entry points from the shared includes into `/tmp/s123spv` and validated every
binary; each byte-for-byte equals the checked-in `shaders/*.spv`:

```sh
glslc -Ishaders shaders/static.vert -o /tmp/s123spv/static.vert.spv
glslc -Ishaders shaders/window.vert -o /tmp/s123spv/window.vert.spv
glslc -Ishaders shaders/static.frag -o /tmp/s123spv/static.frag.spv
glslc -Ishaders shaders/static-cel.frag -o /tmp/s123spv/static-cel.frag.spv
glslc -Ishaders shaders/window.frag -o /tmp/s123spv/window.frag.spv
glslc -Ishaders shaders/window-cel.frag -o /tmp/s123spv/window-cel.frag.spv
glslc -Ishaders shaders/cel.frag -o /tmp/s123spv/cel.frag.spv
spirv-val /tmp/s123spv/*.spv
```

- `spirv-val`: all 7 programs valid.
- Declarations (`spirv-dis`): `static.frag` and `static-cel.frag` have 8 `vec4` material vectors
  (128 B); `window.frag` and `window-cel.frag` have 9 (144 B, finish vector at 128). PBR entries
  bind 4 samplers (`uAlbedoMap`, `uNormalMap`, `uMetallicRoughnessMap`, `uEmissiveMap`); static and
  window cel bind only `uAlbedoMap`. `cel.frag` keeps its 5-vector (80 B) `CelUniform` and one sampler.
  `CopyShaders` includes `static-cel.frag.spv`, `window.vert.spv`, `window.frag.spv` and
  `window-cel.frag.spv`.
- Shared sources: `shaders/common/cel.glsl`, `shaders/common/static-material.glsl`,
  `shaders/common/pbr.glsl`, `shaders/common/window.glsl`.

### Format 6 and the fade fixture

- `project.manifest` is canonical format 6 (`[[Version 6]`, 118537 bytes, 3053 lines) with 196
  `WindowFade` entries and 8 `PartSurfaces` blocks; no legacy reader is shipped.
- `test/fixtures/midori-fades.txt` has 196 tuples and is compared against the converted manifest by
  `ProjectTests`; round-trip, older-version rejection, unrelated-scenario preservation, invalid-edit
  diagnostics and missing-target retention pass.
- Two-cycle round trips preserve inactive layers, empty scopes and explicit overrides equal to the
  inherited value.

### Headless scenarios covered

- Resolver/batch: mixed alpha modes, a slot applying to every primitive sharing its source
  material index, default `-1`, missing slot,
  conflicting assignments, linked reload, editable rename, duplication, undo, generation reuse,
  culled re-entry, opposite directions in one group, mirrored facing, A/B/A transparent runs, camera
  reversal and pose motion. Pose and camera moves do not re-run authoring resolution; shared
  submeshes are not mutated. Ambiguous part identities (same name and submesh range) resolve to the
  imported default on every matching part and produce an ambiguity diagnostic; new assignments to
  them are refused without a history entry. One part-identity and assignment lookup is built per
  layer attach pass and membership change and shared by resolution, diagnostics and the Inspector,
  so part resolution is linear; renaming or deleting one of two ambiguous twins keeps the authored
  key on the original identity and refreshes the remaining target, which resolves uniquely.
  Duplicating a part copies only its effective assignments, so an ambiguous source's suppressed
  assignment is not activated by the copy (including through undo/redo).
  Editable source replacement resets the batch registry
  through attachment destruction, so reused vertex-buffer handles with a new index buffer cannot
  retain stale draw groups.
- Lifecycle: source replacement, missing-slot recovery, layer hide/unload/return, explicit part
  deletion and sibling independence. Explicit deletion removes the owned surface entry atomically and
  undo restores part plus entry; a missing source part stays unresolved and keeps its entry. Clearing
  or undoing assignments while a layer is unloaded keeps authored settings without resolving against
  torn-down renderers, then resolves on reload. Undoing part deletion after the owning layer is
  unloaded and its source evicted restores authored state (no renderer/physics) and attaches plus
  resolves when the source returns.
- Staging: standalone prop surface assignments survive capture, restage, present, fork and undo
  through the full-state creation path (`Zone.spawnPropState`). Materialisation and staging thread the
  scenario name into zone/layer/prop diagnostics where the caller knows it.
- Eligibility/diagnostics: existing unresolved slot fades never block removing another slot or
  editing unrelated lighting; newly introduced ineligible fades are refused. Shared
  `unresolvedAssignments` validation reports missing material slots and invalid fades for both
  environment parts and standalone props, with owner-specific caller formatting. Every surface
  diagnostic identifies its scenario (when known, including through scenario materialisation and
  staging), zone, owner, assignment scope (`Whole` or `Slot N`), expression path (`WindowFade >
  Imported`) and reason — including missing and ambiguous part targets; identically named props or
  zones across separate zones and scenarios stay distinct, project decode failures name the enclosing
  scenario and zone, and edit-time validation carries the same scope/expression context.
- UI-side selection logic: part/prop assignment commits, one history entry per gesture, equal/invalid
  commits suppressed, surface-draft resolution keeps a sibling node's draft and clears only a stale
  same-node draft, rejected drags clear their draft, selection/history changes invalidate drafts
  centrally, flip and opposite-direction siblings, and unresolved layer-part entries are removed
  through the Inspector (one `LayerSettingsSet` step, undo restores). The Layer Inspector caches its
  unresolved-entry scan against layer identity, state, revision, part count, history depth and the
  authored array reference. Scope display distinguishes authored expression from resolved effective
  composition, omitting a fade on opaque or missing material slots via
  `SurfaceResolver.effectiveComposition`.
- Actor cel: body and face reference cases for turning, azimuth crossing and vertical fallback;
  existing animation/outline checks retained. Actor rendering selects `ActorCel`/`ActorOutline` from
  the fixed skinned composition through `Surface.technique` and `SurfaceBinding.actorPipeline`.
- Renderer seam: resolved entries carry generic `SurfaceInstanceData`; `SurfaceBinding` owns static
  and actor pipeline selection; `EnvironmentBatch` contains no static technique cases; GPU pipeline
  creation takes an `InstanceLayout` description. Unassigned slices share `Array.empty` and layer
  edits re-resolve only part keys whose assignment entry changed.

### Not executed in this environment (manual/interactive)

No SDL3 display/GPU session or interactive editor was available here, so the following **remain
pending manual validation** and are not claimed as passing:

- SC-001 visual parity (T002/T026/T046): matched before/after Midori School frames at 6/6.5/7 m,
  interior and dividing plane, both finish cases, ordinary scenery, animated actor face turns and
  expressions, cutouts and outline.
- SC-002/SC-005 (T034): mixed-scene editor views, live cel/PBR isolation, glass ordering with an
  actor between panes, and stream-out/return checks.
- SC-003/SC-006 (T042): interactive Inspector round trips (wrap/expand/flip/unwrap/clear, undo/redo,
  save/reopen twice, external lighting-only edit, second-fade local explanation).
- SC-004 runtime submission/startup checks and clean shutdown resource release on a real GPU.
