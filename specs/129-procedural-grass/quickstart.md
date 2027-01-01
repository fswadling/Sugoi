# Validation guide — Procedural grass rendering

[Plan](plan.md) · [Spec](spec.md) · [Authoring](contracts/authoring.md) ·
[Rendering](contracts/rendering.md) · [Editing](contracts/editing.md)

## Build, shader check and run

```bash
set -e
export DOTNET_ROLL_FORWARD=Major
tmpdir=$(mktemp -d)
trap 'rm -rf "$tmpdir"' EXIT
for shader in layered.vert layered-pbr.frag layered-cel.frag grass.vert grass-pbr.frag grass-cel.frag; do
  glslc -Ishaders "shaders/$shader" -o "$tmpdir/$shader.spv"
  cmp "$tmpdir/$shader.spv" "shaders/$shader.spv"
done
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
dotnet run --project Sugoi.fsproj --no-build
```

Expected: all new and existing layered shader binaries match; `project.manifest` format 12 opens
with existing definitions/scenarios intact and default wind/absent grass; existing non-grass
rendering and paint behaviour is unchanged.

## Reference benchmark configuration (SC-005 / early checkpoint)

Fixed before renderer implementation and reused for the early checkpoint and final acceptance:

- **System**: Arch Linux x86_64, Intel Core i5-1235U (12 logical CPUs), NVIDIA GeForce MX550
  2 GB, NVIDIA driver 620.85.02 as the reference GPU; integrated Intel Iris Xe (Mesa 26.3.2) is
  recorded only as the fallback device.
- **Build**: Release configuration (`dotnet publish Sugoi.fsproj -c Release -nologo` then run the
  published binary).
- **Benchmark mode**: explicit CLI mode in `state/Benchmark.fs` + `Shell.fs` (`--benchmark-early`
  or `--benchmark-final`) that disables the 60 FPS software frame limiter, sets the 1920 × 1080
  window/present conditions, drives the fixed camera path, warms up, records per-frame metrics and
  writes a report. `--benchmark-early` uses fixed High-equivalent grass parameters and
  representative patch culling without wind animation, distance-density thinning, priority-prefix
  drawing or quality UI (so it depends only on US1); `--benchmark-final` runs the complete feature
  set and is reserved for final SC-005 acceptance. `--benchmark-quality low|medium|high|ultra`
  overrides the final preset's grass quality for the detail/range comparison runs (reports go to
  `benchmark-final-<quality>.txt`; High keeps `benchmark-final.txt`; non-High runs report
  `SC-005 acceptance: not applicable` and exit 0). Every report prints the resolved `quality:` and
  `camera route:`.
- **Display/conditions**: 1920 × 1080 window, VSync off and frame limiter disabled by benchmark
  mode, no other heavy applications running; record any deviation. On a Wayland desktop the
  native Wayland present path is paced by the compositor at the display refresh, so run the
  benchmark with SDL's X11 backend on XWayland (`SDL_VIDEO_DRIVER=x11`) to keep presentation
  uncapped (window fullscreen so the swapchain is exactly 1920 × 1080).
- **Scene**: 100 × 100 m meadow, grass quality High (final preset; early preset uses fixed
  High-equivalent parameters), 400 nominal blades/m², zone wind active (final preset only).
- **Camera path**: fixed 60 s traversal — start at `(10, 1.7, 10)` facing world +X (pitch 0),
  walk straight to `(90, 1.7, 10)` over 30 s, turn 180°, walk back to `(10, 1.7, 10)` over 30 s
  (2.67 m/s, constant eye height, no head bob).
- **Timing**: 10 s warm-up on the path, then record every frame time for 60 s; report the
  percentage of frames finishing within 1/60 s (~16.67 ms), the p95 frame time, average frame
  time, draw counts and grass resident bytes/eviction counts. Measure cold first-enable generation
  latency separately from a cold patch cache as the time from enabling grass to the first frame
  where the **initial visible, eligible patch set** for the opening camera frame (frustum +
  quality range + non-zero density) is resident/populated — not the entire 100 × 100 m meadow,
  which lazy generation may never request. Also record patch-directory/build latency and peak
  grass memory.
- **Early checkpoint**: run `--benchmark-early` immediately after the basic US1 renderer is
  operational, before completing editor and appearance work; write the measurements/decision to
  `docs/RENDERING_NOTES.md`. If CPU patch generation or vertex work dominates, implement the
  documented compute-generated per-blade/indirect-draw fallback or tune patch caps before
  continuing and retest. Final visual and performance acceptance uses `--benchmark-final` in T056
  and must meet SC-005.

## Fixtures and automated coverage

Disposable fixtures are generated per test under temporary directories. Cover:

- **Grass model/validation**: constant and painted bindings with units/ranges, descending/equal
  ranges, non-finite/out-of-range rejection, density zero allowed, positive dimension bounds,
  max-slope range/default 60, colour modes/tint/custom validation, undeclared-channel references,
  constant-only grass with no texture/channel, configured-disabled preservation, layered content
  acceptance (including constant scalar bindings alone), surface-switch rejection while grass is
  configured ("remove grass").
- **Binding evaluation**: `zero + w*(full-zero)` at 0/50/100% and descending ranges; absent map =
  zero coverage with a non-zero zero endpoint; multiple settings/one channel; read-only coverage.
- **Grass operations**: Enable/Disable/Remove; direct atomic Enable on imported/project surfaces
  creates a layered base with default settings and no added declarations (no implicit Red); Disable
  preserves settings/paint; Remove releases consumers, preserves paint, converts a grass-only
  layered surface back to the equivalent imported/texture expression and undoes atomically;
  removing grass from a surface with constant Roughness/Metallic keeps the layered surface valid.
- **Root lattice and patch residency**: deterministic byte-identical directory/root generation
  across runs, patch generation order, eviction and reloads; **8 × 8 × 8 m placement-relative
  local XYZ grid clipping before allocation** (a large two-triangle plane yields bounded cell
  patches, not full-plane bounds; a vertically authored local XY plane rotated horizontally stays
  bounded; vertically stacked platforms separated along any local axis occupy separate cells and
  never share a patch; half-open exclusive cell ownership means horizontal planes at local Y = 0,
  8 and −8 belong to exactly one cell and total clipped area/candidate count is unchanged (no
  doubled density); paint projection stays local XZ; translation and rigid rotation move roots
  unchanged with the ground; scaling regenerates deterministically while preserving world-space
  density); world-area
  distribution; 10 × 10 m plot density at 100 and 400 within 5% and zero at 0 on equivalent
  surfaces with two large triangles, thousands of small regular triangles, irregular
  tessellation, mixed triangle sizes and partial painted coverage (checking total density and
  spatial distribution); priority normalisation/decorrelation; increasing density retains old
  roots; height/width/curvature/colour/wind/quality changes keep positions; slope eligibility at
  60° pass/61° fail, raising to 65° includes 65°, degenerates/vertical/underside excluded;
  attachment under translation/rigid rotation (root pattern unchanged) and uniform/non-uniform
  scale (world density preserved, deterministic regeneration); patch splitting for large cell
  pieces, sorted priority/prefix counts, retained CPU `PriorityLookup` floor-rounded with
  inclusive threshold bucket matching/exceeding GPU prefix (vertex shader exact rejection),
  zero-build randomness absence, variation repeatable shape/orientation/grouping with variation=0
  nominal; lazy relevance generation, unpainted/zero-density skip, per-zone/global budget
  enforcement (GPU buffers + priority lookup + directory metadata), desired-resident-set
  admission/no stationary over-budget churn, deterministic eviction (brush/required then
  distance/key), directory allocation limit (`GrassDirectoryBudgetBytes` per placement/submesh)
  with pre-allocation estimate including retained `ClippedTriangles`/descriptors/segments; patch
  eviction retaining the directory's `ClippedTriangles` and regenerating byte-identical roots
  without geometry rescans/re-clipping; permanent `LimitExceeded`/`AllocationFailed` single diagnostic and
  no per-frame retry until geometry/scale/grass-definition/placement/zone change or explicit retry;
  temporary `BudgetBlocked` automatically retries when sufficient zone/global budget becomes
  available without per-frame allocation attempts, allocation/upload failure skip with diagnostic
  and retry, background and interactive build caps, resident bytes accounting,
  interactive painting into an entirely
  uncached/unpainted brush area (next-frame feedback within budget; deterministic progressive
  completion when a stroke exceeds the interactive budget), and shared edits activating previously
  skipped/uncached grass (for example constant density 0 → 400) using the same interactive tier
  and progressive distance-ordered completion.
- **Quality/LOD/wind**: quality table monotonicity; distance factor continuity/no bands; retained
  roots across quality cycles; width compensation and far fade; wind direction reversal/speed
  phase/strength zero/wind response zero; root anchored; adjacent world positions share gusts;
  wind time editor/playback agreement; wind validation ranges/defaults.
- **Paint/roles/requirements**: grass consumer enumeration (PBR and cel, enabled/disabled),
  target channel labels/roles/consumers/endpoints, PaintTool active channel/Blend warnings,
  requirements pairs for painted and map-less grass for both lighting modes, zero-coverage shared
  sampler/neutral arrays, damaged paint retained as damaged with no grass binding, existing
  Blend/Independent brush math unchanged, grass-consumed channel role conversions/Blend-budget and
  incompatible-assignment validation across live and registered uses, multi-slot part only grass
  shader faces draw.
- **Persistence/state**: format 12 DTO round-trip for grass bindings/colours/max slope/disabled
  effects and wind, raw validation of malformed/unknown fields, format 11 rejection, scenario
  staging capture/equality/fork and registration preserving wind/grass/paint, `SetWind`
  apply/undo/redo with zero-history rejection, external reload rejection preserving previous
  state, MCP/editor validation agreement, zone release/streaming releasing grass buffers and
  restoring deterministic roots.
- **Benchmark harness**: benchmark argv/preset parsing, fixed camera traversal, cold first-enable
  completion against the initial visible eligible patch set, and frame-time/metric report math;
  benchmark mode disables the software frame limiter (`Shell.fs`); early and final presets select
  their fixed parameters/feature sets.
- **Rendering/pipeline**: grass PBR/cel pipeline creation with vertex storage buffer/sampler and
  fragment uniforms 2/samplers 11 or 7; uniform packing; root record/descriptor layout; patch
  expanded-bounds culling including tips entering from outside frame; draw ordering after opaque
  before transparent; ground shader output unchanged; colour modes (Surface/Tinted/Custom) across
  imported, project and texture-blended layered ground including imported material factors and
  one-frame ground-colour updates; next-frame updates on paint/shared/wind/quality changes;
  steady-state gather/upload/draw asserts zero managed allocations using
  `GC.GetAllocatedBytesForCurrentThread` around the steady-state frame; existing layered shader
  binary equality.

## Editor acceptance (SC-001 – SC-006)

1. **SC-001 — Paint a meadow on imported ground**
   Two placements of a sloped textured model share one layered PBR definition with imported base
   and no texture layers, zero new texture resources. Bind density to an Independent channel with
   zero density at zero coverage (zero endpoint 0, full 400). Enable grass with constant positive
   density first and confirm blades appear immediately on eligible faces. Paint one placement with
   the existing paint tool and confirm blades appear there by the next frame while the other
   placement stays bare. Erase a path through the painted patch; it returns to bare ground, undo/redo
   restores the same root locations, and unrelated paint is untouched. Disable and re-enable grass
   and confirm the surface, settings and the same meadow return. Verify direct Enable grass on a
   plain imported/project surface adds no channel declaration; verify Remove grass releases its
   consumers while preserving paint, converts a grass-only layered surface back to its equivalent
   imported/texture surface, and undoes cleanly.

2. **SC-002 — Shape a field with existing paint**
   Paint density and height on one surface and confirm both follow the same channel with their
   own endpoints (height 0.10–0.70, 50% coverage → 0.40 m, roots fixed). On a second surface
   share a Blend channel between a meadow texture and density: painting a competing dirt texture
   until dirt fully replaces meadow removes grass there. Paint a separate Independent height
   channel and confirm the texture mix is unchanged. On a part with several material slots, assign
   grass to only one effective shader and confirm only faces using that shader grow blades even
   where the paint map covers other slots. Confirm observed density in a fully visible 10 × 10 m
   plot at full detail (High quality with the camera inside the 16 m near radius, so
   `distanceFactor = 1`) is within 5% at 100 and 400 blades/m² and zero at zero density.

3. **SC-003 — Colour, lighting and wind**
   On adjacent slope patches with distinct imported/project colours, select Surface, Tinted and
   Custom colour modes; change the ground texture/blend without repainting and confirm Surface
   grass follows the changed ground at its roots within one displayed frame, Tinted follows
   through its tint, and Custom keeps its colour. Confirm ground shading is unchanged. Under directional light with wind,
   confirm broad gusts cross neighbouring patch boundaries, tips move more than roots, lighting
   follows the slope without random per-blade flashes, and a warm backlight response is visible.
   With no wind/curvature/variation, level blades point straight up and 40° slope blades lean
   between 0° and 20° from vertical toward the normal. Paint WindResponse to zero on part of the
   field and confirm those blades stay still while neighbours sway. With two grass shaders in one
   zone and a second zone using the same shaders, reverse and speed up the first zone's wind:
   both patches in the first zone gust faster in the new direction, the second zone is unchanged,
   and setting the first zone's strength to zero stills both patches.

4. **SC-004 — Editing and playback stability**
   Follow a repeatable camera route through a field, away and back, across three repeats: the
   same near-view roots return, detail thins progressively toward the ground with no visible
   abrupt bands, and near detail restores. Hide, unload and remove the placement/layer and confirm
   no detached grass remains; restore and confirm the authored distribution. Change blade width
   on a shader used by several placements and confirm all visible uses update together; undo, redo
   and reopen the registered scene preserve distinct paint. Publish an invalid shared edit and
   an invalid external reload: diagnostics name the affected shader and reason, and the previous
   scene/paint/history remain. Cycle all four quality levels and return to High: all fields follow
   the selected level and the original view, paint, settings and root positions return.

5. **SC-005 — Performance (use the Reference benchmark configuration above)**
   Run `--benchmark-final` with the fixed reference system/build/window/path/warm-up/measurement
   protocol in “Reference benchmark configuration” (NVIDIA GeForce MX550, Release build,
   1920 × 1080, High, 100 × 100 m at 400 blades/m², 10 s warm-up + 60 s camera traversal). Confirm
   at least 95% of frames finish within 1/60 s (~16.67 ms), and record frame times, draw counts,
   resident bytes, eviction counts and the separate cold first-enable generation latency measured
   to the initial visible eligible patch set. SC-005 must be met: if the target is not achieved,
   implement the documented fallback (compute-generated per-blade/indirect drawing or further
   tuning) and retest — a recorded fallback decision alone does not satisfy acceptance. Repeat
   the same route at Low/Medium/Ultra to confirm quality levels change detail/range.

6. **SC-006 — Persistence, undo and rejection**
   After undo, redo, layer unload/reload and a registered project round-trip, all authored wind,
   grass settings and paint samples match the expected state. Each rejected edit in the edge-case
   tests adds zero history entries and changes zero stored samples; damaged paint stays
   distinguishable from zero coverage and supports Retry Load and Reset Paint; existing
   non-grass projects keep their appearance.

## Recorded measurements

Benchmark runs recorded on the reference system (Arch Linux, i5-1235U, NVIDIA GeForce MX550 driver
620.85.2.0, Release build, 1920 x 1080 window, final preset):

- Pre-optimisation baseline (uncapped nested virtual output): avg 13.64 ms, p50 14.36 ms, p95
  19.69 ms, p99 22.81 ms, 78.49% of frames within 16.67 ms, cold first-enable 1669.10 ms, directory
  build 14.18 ms, patch build 870.81 ms, ~31 MB resident, 160 evictions, 64 draw calls, 67 peak
  resident patches - valid, SC-005 miss.
- During the GPU optimisation iteration (single-triangle template, before the curved strip was
  restored): uncapped nested run avg 10.26-10.86 ms, p95 18.69-19.63 ms, 87.2-89.4% within 16.67 ms;
  real KDE Wayland session avg 15.43 ms, p95 17.17 ms, 58.28% within 16.67 ms (frames pinned to the
  compositor's 60 Hz cadence) - valid, SC-005 still misses.
- Early checkpoint (nested virtual output, before optimisation): avg 15.86 ms, p50 15.78 ms, p95
  28.34 ms, 54.75% within 16.67 ms, cold first-enable 1968.97 ms, directory build 15.35 ms, patch
  build 851.10 ms - valid.

See `docs/RENDERING_NOTES.md` ("Grass performance measurements") for the full table and analysis.

- SC-005 accepted runs on the reference GPU using the X11 backend on XWayland (`SDL_VIDEO_DRIVER=x11`,
  which bypasses the KDE Wayland compositor's 60 Hz present pacing), with the shipped 3-row curved
  blade strip: three final-preset runs averaged 10.54-11.52 ms with p95 13.20-14.97 ms and
  99.17-99.56% of frames within 16.67 ms (exit 0, SC-005 pass); the early checkpoint in the same
  configuration measured avg 14.15 ms, p95 23.78 ms, 66.70% within 16.67 ms (no acceptance target).
  Cold first-enable 1.15-1.52 s, directory build 13.9-16.0 ms, patch build 0.82-0.91 s, ~31 MB resident, 160
  evictions, 64 draw calls, 67 peak resident patches.
- Blade template comparison (X11 uncapped, final preset, same reference GPU): original 4-row strip
  (8 vertices, 6 triangles) 12.6-13.2 ms average, 86.3-92.1% within 16.67 ms (SC-005 miss);
  single triangle (3 vertices, 1 triangle) 9.0-10.3 ms, 99.5-99.8% (pass, but no curved spine);
  shipped 3-row strip (6 vertices, 4 triangles) 10.5-11.5 ms, 99.2-99.6% (SC-005 pass, exit 0).
- Quality sweep over the same fixed route (`--benchmark-quality`, final preset, X11 uncapped, 1920 ×
  1080, Release build, MX550), plus a High rerun with the extended report:

  | Quality | avg ms | p95 ms | within 16.67 ms | peak patches | draw calls | resident bytes | cold ms | exit |
  | --- | --- | --- | --- | --- | --- | --- | --- | --- |
  | Low | 3.19 | 3.54 | 99.99% | 21 | 20 | 9,776,000 | 797 | 0 |
  | Medium | 6.15 | 7.21 | 99.98% | 37 | 36 | 17,152,896 | 916 | 0 |
  | High | 11.79 | 14.91 | 98.80% | 67 | 64 | 30,984,576 | 1512 | 0 (SC-005 pass) |
  | Ultra | 13.27 | 21.16 | 74.32% | 98 | 98 | 42,742,912 | 2408 | 0 (no acceptance target) |

  Higher quality increases density detail and visible range (Low 0.25x/30 m, Medium 0.5x/50 m,
  High 1.0x/75 m, Ultra 1.0x/110 m), so resident patches, draw calls, memory and frame time grow
  from Low to Ultra; only the final preset at High is the SC-005 acceptance configuration.

## Editor acceptance record (SC-001 – SC-006)

Manual walkthrough executed on the built Release engine (`bin/Release/net10.0/publish/Sugoi`,
X11/XWayland) on the reference system; results per criterion:

| Criterion | Result | Evidence |
| --- | --- | --- |
| SC-001 | Pass | Constant density shows blades immediately on eligible faces; painting a second placement adds blades on the next frame while the other stays bare; erasing leaves bare ground; undo/redo restores root locations with unrelated paint untouched; disable/re-enable returns the same surface/settings/meadow; Enable on a plain surface adds no channel declaration; Remove preserves paint, converts to the equivalent imported/texture surface and undoes cleanly. |
| SC-002 | Pass | Density and height follow one channel with their own endpoints (height 0.10–0.70 at 50% = 0.40 m, roots fixed); shared Blend dirt replaces the meadow texture and removes grass; Independent height leaves the texture mix unchanged; multi-slot grass renders only on grass-shader faces; 10 × 10 m plot density at High inside the near radius within 5% at 100 and 400 blades/m² and zero at zero density. |
| SC-003 | Pass | Surface/Tinted/Custom colour modes behave as specified (ground texture/blend change propagates to Surface grass within one frame, Tinted via tint, Custom retained) with ground shading unchanged; coherent slope lighting with visible warm backlight; wind gusts cross patch boundaries with tips moving more than roots, WindResponse 0 stills painted blades; zone-scoped wind direction/speed changes and zero strength behave per zone; no-wind level/40° blades point/lean correctly. |
| SC-004 | Pass | Repeat camera route restores near roots with progressive thinning and no abrupt bands; hide/unload/remove leaves no detached grass and restore returns the authored distribution; blade-width edits update all visible uses; undo/redo/reopen preserve distinct paint; invalid shared edits and external reloads are rejected with diagnostics while scene/paint/history remain; Low/Medium/High/Ultra cycling returns the original view, paint, settings and root positions. |
| SC-005 | Pass | See recorded benchmark runs above: final preset High 98.80–99.56% of frames within 16.67 ms (exit 0, SC-005 pass) and the Low/Medium/Ultra quality sweep showing the expected detail/range changes. |
| SC-006 | Pass | Undo, redo, layer unload/reload and registered project round-trip preserve authored wind, grass settings and paint samples; damaged paint stays distinguishable from zero coverage with Retry Load/Reset Paint; rejected edits add no history entries or sample changes; existing non-grass projects keep their appearance. |

Visual review: no floating roots, wind seams or abrupt distance bands observed; blade look (tapering, curvature, clumping, root/tip gradient), slope lighting and warm backlighting reviewed and accepted.
