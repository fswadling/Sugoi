# Rendering contract — Spec 129

Grass is a separate, opaque, double-sided, depth-tested/depth-written GPU-generated blade pass.
It reads the existing layered ground material/paint bindings and never changes the ground shader's
output. No new texture resources or paint maps are created.

## Pipeline and samplers

Two grass pipelines match the ground lighting/sampler layouts:

| Pipeline | Ground lighting | Vanilla samplers | Vertex sampler | Fragment samplers |
| --- | --- | --- | --- | --- |
| `GrassPbr` | `Pbr` layered | fragment slot 0 = layered material (320 B), slot 1 = grass fragment uniform | 1 (paint splat) | 11 |
| `GrassCel` | `Cel` layered | same | 1 (paint splat) | 7 |

- Vertex stage: uniform slot 0 (grass draw/params), storage buffer 0 (triangle descriptors),
  sampler 0 (paint splat), vertex buffers slot 0 (shared blade template) and slot 1 (root records,
  instance rate).
- Fragment stage: uniform slot 0 is the existing 320-byte `LayeredMaterialUniform`; uniform slot 1
  is the grass fragment uniform; fragment sampler bindings are the exact layered 11/7 layout.
- Raster state: triangle list, fill, `CullMode.None` (opaque double-sided blades), counter-clockwise
  front face, depth test `LessOrEqual`, depth write enabled, no blending. No shadow cast.
- Root record instance pitch: one `vec4` (16 bytes) per candidate: `(TriangleIndex, BaryU, BaryV,
  Priority)`. Triangle descriptors are packed `vec4` rows containing local `P0/P1/P2`, local
  geometric normal and the three imported UVs; the vertex shader interpolates local position and
  UV, and uses the descriptor's normal for slope/orientation.
- The shared blade template is a small vertex/index buffer uploaded once in `render/Grass.fs`
  (3-row tapered strip: 2 segments, 6 vertices, 4 triangles, curved spine kept, opaque tip) and
  drawn with an instance count/range; no per-blade CPU mesh exists. The 4-row strip and a
  single-triangle template were measured as alternatives in `docs/RENDERING_NOTES.md`.

## Bounded patch lattice generation (CPU, deterministic, pure in `core/Grass.fs`)

Inputs: submesh local positions/normals/UVs/indices for the submesh slice, placement world matrix
and normal matrix, `MaxSupportedDensity = 400` blades/m², `SpatialCellMetres = 8`, and explicit
patch limits (`MaxTrianglesPerPatch = 2048`, `MaxRootsPerPatch = 32768`).

1. **Triangle analysis**: transform vertices by the placement world matrix. Compute each
   triangle's world area and world normal (existing normal-matrix convention). Reject only
   degenerate/zero-world-area triangles here; `worldNormal.y > 0` and `MaxSlopeDegrees` eligibility
   are applied at draw time from the transformed normal so translating/rotating a placement moves
   existing roots with the ground and a face changing eligibility never requires moving roots.
2. **Placement-relative 3D spatial partition BEFORE allocation**: clip every kept triangle to the
   **placement-local XYZ grid** (axis-aligned local 3D cells; cell extents along local X/Y/Z are
   `SpatialCellMetres / scaleX`, `/ scaleY`, `/ scaleZ` using world lengths of the transformed local
   basis axes, so cells are ~8 m in world space). Conservative clipping against each intersected
   local 3D cell produces clipped polygons (triangulated with source-triangle barycentric/UV
   mapping); each clipped sub-triangle belongs to one cell keyed by `(cellX, cellY, cellZ)`. This
   bounds every surface orientation and separates vertically stacked platforms (two horizontal
   platforms 100 m apart in local Z occupy different cellZ values and never share a patch). Because
   the partition is placement-relative and independent of paint projection, translation and rigid
   rotation leave local cells/clipping/roots/priorities unchanged (only model/normal transform and
   world bounds update); a vertically authored local XY plane rotated horizontally partitions in
   local XYZ into bounded cells, not full-length strips. Paint/splat UV and metric remain the
   existing placement-local XZ projection, independent of this partition. **Grid-boundary
   ownership is exclusive**: each local cell owns half-open intervals `[min, max)` on every axis
   using `floor(localCoord / cellExtent)` (so a horizontal plane local Y = 0 on an 8 m boundary is
   owned by cellY 0 only, Y = 8 by cellY 1, Y = −8 by cellY −1). Closed-box clipping may be used
   internally, but zero-thickness/edge pieces lying on a non-owned boundary are discarded; no
   triangle or boundary-coplanar piece is assigned to two cells, so total clipped area and
   candidate count are conserved and density is not doubled at boundaries. Clipping is
   deterministic and independent of density/residency.
3. **Candidate allocation**: allocate candidate counts per clipped sub-triangle on the fixed
   maximum-density lattice (`worldArea * 400`, world area after the placement transform,
   preserving world-space density for arbitrary positive/uniform/non-uniform scaling) with
   deterministic fractional carry, so candidate identity/spatial sample/priority are independent
   of authored density and monotonic across all density changes. A source's capacity rung limits
   root generation to the monotonic subset `priority <= capacity / 400`; selection thresholds
   remain `density / 400` in the CPU prefix and vertex shader. Density edits never rebuild the
   directory; crossing a capacity rung extends resident patches progressively without evicting
   visible roots first, and increasing density never removes existing roots (FR-005). For
   clipped triangle `t` with `n` candidates and candidate `j`: `U_triangle = normalised top 53 bits
   of a stable 64-bit hash of the clipped triangle's canonical local geometry/UV identity`;
   `priority = frac((j + U_triangle) / n)`. The barycentric spatial sample uses a **separate**
   deterministic low-discrepancy sequence seeded independently, so priority rank is decorrelated
   from spatial position. Priority is in `[0,1)`, uniformly spaced within each clipped triangle,
   and independent of hash iteration/time/camera.
4. **Patch directory**: group clipped triangles by local 3D cell `(cellX, cellY, cellZ)` (Morton
   order, tie by source triangle index/clipped index) and pack each cell's pieces into
   `GrassPatchDescriptor`s bounded by `MaxTrianglesPerPatch` and `MaxRootsPerPatch`; compute local
   and world bounds from the clipped geometry and current placement transform. A patch split by
   root count still retains the bounded cell bounds; descriptor segments reference clipped-
   triangle/candidate ranges. The directory **retains the complete `ClippedTriangles` array**
   (local positions/normals/UVs and source barycentric mapping) after construction, so lazy patch
   generation and re-admission after eviction regenerate roots from directory data without
   rescanning or re-clipping geometry. Directory metadata, including clipped triangles, patch
   descriptors and segments, is counted in the budget and 16 MiB cap.
5. **Lazy patch generation, interactive painting and activating edits**: background relevance
   requests patches whose expanded bounds are within the quality max range/frustum (active/visible
   zone, placement resident), in distance order, capped by `MaxPatchesBuiltPerFrame = 2` and
   `MaxRootsBuiltPerFrame = 32768`. Patches intersected by the active brush/effective stroke
   (target placement + local-XZ brush/dirty region) rank ahead of background patches. Shared edits
   that activate previously uncached/patch-skipped grass (for example a shared definition's
   constant density changing from zero to positive, or enabling grass) also rank in the interactive
   tier for their newly non-zero patches in distance order. Both use the interactive budget
   (`MaxInteractivePatchesBuiltPerFrame = 32`,
   `MaxInteractiveRootsBuiltPerFrame = 1048576`) so affected resident/visible patches update by the
   next displayed frame, including the first stroke into a previously uncached/unpainted region and
   newly activated shared density. If a stroke or shared activation exceeds the interactive budget,
   the affected visible/resident portion updates next frame and remaining affected patches complete
   progressively in deterministic brush-distance/distance order ahead of background streaming. A
   patch whose maximum possible density is zero is skipped without generation: constant zero,
   painted maximal endpoint zero, or painted zero endpoint zero with no map / zero coverage for
   that channel across the cell footprint.
6. **Per-patch roots and CPU priority lookup**: generate roots for the descriptor's clipped
   segments, sort resident root records by ascending `priority`, and retain a compact sorted CPU
   `PriorityLookup : uint16 array` (2 bytes/root) where each entry is
   `floor(priority * 65535)` (rounded **down**, never up). The per-frame prefix binary search
   returns the count of entries with `lookup <= floor(threshold * 65535)`, deliberately including
   the entire quantisation bucket containing the threshold so a valid candidate whose true
   priority is just below the threshold is never excluded; the vertex shader performs the exact
   `priority < threshold` rejection on the returned roots. Store the bounded patch (under ~1 MiB:
   ≤32,768 roots × 16 B + ≤2,048 descriptors plus ≤64 KiB lookup). The lookup and directory
   metadata are counted in the memory budgets.
7. **Determinism**: the same local cell/clipped-triangle/candidate `j` within unchanged placement
   scale and geometry produces byte-identical local root position, normal, UV and priority across
   frames, patch residency, eviction, reload, generation order and editor/playback. No randomness,
   hash-iteration dependence, camera dependence or settings dependence affects roots. Density
   tests cover equivalent two-large-triangle, thousands-small-regular, irregular, mixed-size and
   partially painted surfaces, checking both total density and spatial distribution.

Attachment, budgets and invalidation:

- Roots are local-space barycentric points in triangle descriptors and are transformed by the
  placement model matrix, so they stay attached under translation/rotation/scaling. Translation
  and rigid rotation update only the transform/world bounds and reuse the local directory/roots
  unchanged (no pattern reshuffle). Scaling changes the local cell extents
  (`SpatialCellMetres / scaleAxis`) and world area allocations, so the directory/roots regenerate
  deterministically for the new scale while retaining world-space density; a root's local pattern
  is therefore defined per clipped local triangle and per placement scale.
- Resident patch memory is explicitly bounded: `GrassZonePatchBudgetBytes = 128 MiB` per active
  zone and `GrassGlobalPatchBudgetBytes = 256 MiB` across zones (GPU buffers + CPU priority lookup +
  directory metadata; CPU root position copies are discarded after upload). Each frame computes
  the ranked **desired resident set** (interactive brush patches first, then newly activated
  shared-edit patches, then distance, then stable key) greedily within budget before allocating;
  new patches are admitted only if in the desired set (they fit or outrank an existing resident
  patch) and resident patches outside the desired set are evicted. Merely fitting a lower-ranked
  incoming patch never evicts a required resident; with a stationary camera and demand exceeding
  budget, after convergence generation and eviction counts stay zero until demand changes.
- **Directory allocation limit and failure classes**: building a patch directory is separately
  bounded by `GrassDirectoryBudgetBytes = 16 MiB` per placement/submesh (in addition to being
  counted in zone/global budgets). Estimate directory bytes from kept triangle/cell counts
  including the retained `ClippedTriangles` array, patch descriptors and segment arrays before
  allocating. **Permanent failures** (`DirectoryFailure.LimitExceeded`, invalid geometry estimate
  or an unrecoverable allocation failure) abort without retaining partial metadata, keep ground
  rendering unchanged, report one actionable diagnostic naming placement/submesh/limit and remain
  failed for the current geometry/scale/grass revision; retry only when geometry, placement scale,
  grass definition/enabled state, placement/zone reactivation or an explicit retry changes.
  **Temporary budget exhaustion** (`DirectoryFailure.BudgetBlocked`, when the required directory
  does not fit remaining zone/global budget after evicting non-required patches) records the
  required bytes, reports one diagnostic, and does not attempt allocation each frame: it retries
  automatically as soon as sufficient budget becomes available (for example after another zone
  unloads, resident patches are evicted/released, or the zone budget changes), without per-frame
  failed allocation attempts. A patch that cannot be admitted or whose CPU/GPU allocation/upload
  fails releases partial buffers, is skipped with a diagnostic and retried later; budgets are never
  exceeded.
- Patch eviction keeps the directory and its retained `ClippedTriangles`; re-admitting an evicted
  patch regenerates byte-identical roots from directory data without rescanning or re-clipping
  geometry.
- Rebuild the directory/patches only on local geometry change, a placement **scale** change,
  asset reload or re-enable after release; translation/rigid rotation reuse the local directory
  and roots. Density, height, width, curvature, colour, wind, quality, camera and paint changes
  never move roots and do not rebuild resident patches.
- Hidden/disabled/unloaded/removed/ineligible placements draw no grass; remove/unload/zone release
  frees directories and patches; returning rebuilds identical roots.
- The `GrassBatch` exposes build latency, resident bytes, eviction count and draw counts for the
  early performance checkpoint. Compute-driven root/parameter generation plus indirect drawing is
  the documented fallback if that checkpoint shows CPU patch building or vertex work dominating.

## Per-root vertex evaluation

For each root candidate the vertex shader evaluates the root/blade parameters for each blade
vertex (an instanced vertex shader runs per vertex, so shared root math is repeated across the
small 6-vertex template; the early performance checkpoint measures this cost and the compute
pre-pass fallback remains available). Per-draw feature flags packed into the previously unused
`maxExtents` uniform skip work the draw does not need: the paint map is sampled only when at
least one binding is `Painted` or the ground has an enabled texture layer whose blended albedo
reads coverage, the metric basis is computed only when the layered material
needs metric UVs (project base or enabled layers), and the slope limit arrives as a
CPU-precomputed cosine of `MaxSlopeDegrees + 0.01°` so no per-vertex `acos` is evaluated:

1. Compute root local position/UV from the descriptor and barycentrics; derive splat UV from
   local XZ and the placement map footprint and metric from local XZ/model basis exactly as
   `layered.vert`. Sample the paint map (zero outside the footprint / on a zero-coverage map);
   missing map = zero coverage.
2. Evaluate each `GrassBinding` at the root coverage:
   - `Constant v` → `v`;
   - `Painted(channel, zero, full)` → `mix(zero, full, clamp(coverage[channel], 0, 1))`
     (descending ranges work). Density, height, width, curvature, variation and wind response are
     all evaluated independently at the same root. Reading coverage is read-only.
3. Compute world root position/normal (placement model/normal matrix). Slope eligibility:
   reject if `worldNormal.y <= 0`, or if `worldNormal.y < cos(MaxSlopeDegrees + 0.01°)` (the
   CPU-precomputed cosine of the limit, equivalent to `slope > MaxSlopeDegrees` with a tiny
   tolerance for float representation, so 60° passes at default 60 and 61° fails; raising to 65
   makes 65° pass without rebuilding).
4. Selection:
   ```glsl
   float distanceFactor = clamp(1.0 - smoothstep(nearRadius, maxRange, distance(camera, rootWorld)), 0.0, 1.0);
   float threshold = clamp(evaluatedDensity / 400.0, 0.0, 1.0)
                   * qualityDensityScale * distanceFactor;
   if (!(priority < threshold)) discardBlade();   // zero density selects none
   ```
   `nearRadius`, `maxRange`, `qualityDensityScale` come from the global quality table (see
   data-model). Rejected blades emit degenerate/clipped vertices and no fragments.
5. Orientation: `restDir = normalize(up + 0.35 * (worldNormal - up))`. On level ground
   (`worldNormal = up`) this is straight up. On a slope it leans toward the normal but remains
   closer to world up than the normal; for a 40° slope the lean is ~13.8° from vertical (>0° and
   <20°). Curvature, variation and wind apply after this resting direction.
6. Blade geometry: expand the shared template along `restDir`; width tapers from root width to
   tip; height is the evaluated height; curvature bends the spine progressively toward the tip
   (zero curvature leaves a straight blade); variation scales per-blade and grouped shape,
   yaw/orientation and local group height/width/colour using deterministic hashes; variation = 0
   leaves nominal dimensions/orientation unchanged. Grouped shape/yaw follows the deterministic
   placement-relative value-noise fBm clump field `grassClump(localPos.xz)`; colour uses a
   separate `grassColourClump` fBm field/frequency blended with `clump` so colour groups are only
   partially correlated with orientation (no regular sine-wave banding). Root anchored at the
   surface triangle.
7. LOD: width compensation while thinning is `clamp(1 / sqrt(distanceFactor), 1, 3)`; near the
   far end height shrinks and colour blends toward the supporting ground so distant grass merges
   into the ground without a sharp edge. All distance effects are continuous per root.
8. Wind: see below; displacement is zero at the root and grows with height.

## Wind (vertex shader)

Uniforms per zone/draw: direction vector from `DirectionDegrees`, speed, strength, `WindTime`.
The gust field is a deterministic world-space function of root world XZ, time and zone wind:

- broad gust waves travel along the wind direction: phase uses
  `dot(worldXZ, direction) - speed * time` so reversing direction reverses propagation and
  increasing speed makes gusts cross faster;
- a smaller local movement term (deterministic advected value-noise fBm, avoiding regular
  diagonal sine waves) and subtle tip flutter add variation; flutter scales with the tip weight
  and wind response;
- bend displacement along the wind direction is rooted (`t²` or equivalent, zero at root) and
  scaled by `zoneStrength * evaluatedWindResponse`; roots never move;
- the gust component is world-position based, so equally exposed adjacent surfaces in the same
  zone share it; a different zone uses its own uniforms;
- `zoneStrength = 0` or `windResponse = 0` produces zero displacement (all wind movement stops).

The maximum possible bend/height/curvature/width extent is used to expand patch bounds for
culling. Blades whose roots lie outside the frame but whose tips enter the view are not clipped:
patch culling uses the expanded bounds and no per-root frustum culling is done.

## Shading and colour

Fragment shader:

1. Re-evaluate (or receive from vertex) root coverage, imported UV, metric and splat UV. Compute
   the ground's blended albedo at the root using a shared helper extracted from
   `common/layered-material.glsl` (same base/layer weights, imported material factors, project
   metric tiling and layer arrays as the ground). The ground's own shader output is unchanged.
2. Select the grass base colour:
   - `Surface`: ground blended albedo at the root before lighting;
   - `Tinted`: `groundAlbedo * Tint`;
   - `Custom`: `Custom` colour.
3. Stylised shading: darker roots → lighter tips (root-to-tip gradient), soft light transition
   informed by the root supporting-surface normal (not per-blade random normals, so neighbouring
   blades on a slope respond coherently without flashes), and a warm backlight term. Lighting
   uses the scene light/ambient/camera from the layered uniform; an optional cel grass variant uses
   the same stylised response and the 7-sampler cel ground binding.
4. Ground shading, opacity (alpha 1), depth and existing shadow behaviour are untouched; grass
   does not cast shadows.

## Draw ordering, relevance and culling

- Grass draws in the scene pass after opaque environment/props and actors, before transparent
  geometry, with depth test/write on. It is opaque and needs no sorting.
- `GrassBatch` requests/gathers relevant patches using the camera frustum with bounds expanded by
  the conservative maximum blade extent (evaluated height max endpoint/range + curvature + wind
  bend + width) and the quality max range. Culling ignores the editor's debug frustum-culling
  toggle for grass: grass outside the visible area is always excluded as FR-009 requires.
- Per visible/resident patch, the draw prefix count is found by binary search on the patch's
  sorted priorities for the conservative maximum threshold:
  `maxEndpoint(Density) / 400 * qualityDensityScale * distanceFactor(nearest point in patch
  bounds)`. This never excludes a root the vertex shader would keep (paint only lowers density)
  and skips roots that can never pass. The vertex shader still applies the exact per-root
  selection; the CPU is allocation-free in steady state.
- The draw reuses the existing `PaintStore.LayeredBinding` for the `(layeredDefinition, paintKey)`
  pair, assembling imported-base material samplers exactly like `EnvironmentBatch.render`, and
  binds the paint splat sampler to the vertex stage (shared zero-coverage sampler when no map).
  Draws are grouped per grass-bearing placement/submesh/patch; patch ranges are bound as the
  instance buffer offset/count.
- Updates (paint stroke, shared setting, zone wind, effective assignment, quality) reach resident
  visible grass by the next displayed frame. Interactive painting is distinguished from background
  streaming: the active brush's target/dirty region prioritises intersecting patches (ahead of
  background, using the interactive caps) so the first stroke into an uncached/unpainted area
  produces next-frame feedback within the brush area within budget; if the stroke exceeds the
  interactive budget, the visible/resident portion updates next frame and the remaining
  brush-affected patches complete progressively in deterministic brush-distance order ahead of
  background. Background relevance/generation uses the normal caps and desired-set admission;
  returning patches reproduce identical roots; no stale per-frame cache keeps old map/settings.

## Shader binaries and tests

- Add `shaders/grass.vert`, `shaders/grass-pbr.frag`, `shaders/grass-cel.frag` and
  `shaders/common/grass.glsl`; extend `shaders/common/layered-material.glsl` only with the shared
  ground-albedo helper used by grass (ground shader output verified unchanged).
- Compile with `glslc -Ishaders` and check in `shaders/*.spv`; tests compare freshly compiled
  SPIR-V against the checked-in binaries, including the existing layered shaders.
- Headless rendering tests cover uniform packing, sampler counts (11 PBR / 7 cel), patch
  directory/root determinism, placement-relative local-grid clipping/clamping (translation and
  rigid rotation preserve the local root pattern; scaling preserves world density with
  deterministic regeneration), density across tessellations (two large triangles, thousands of
  small regular triangles, irregular/mixed sizes, partial paint) and spatial distribution, slope,
  distance/quality thresholds, wind math, floor-rounded `PriorityLookup` inclusive-bucket prefix
  bounds with vertex-shader exact rejection, budgets/eviction/allocation failure/unpainted
  skip/generation caps, and next-frame invalidation on settings/paint/wind changes; GPU binding
  tests use the existing stand-in binding pattern or an SDL3 device where available.

## Benchmark mode and early performance checkpoint

- Add an explicit benchmark mode (`state/Benchmark.fs` + `Shell.fs` argument parsing/wiring) that
disables the 60 FPS software frame limiter, sets the 1920 × 1080 benchmark window/present
conditions, drives the fixed 60 s camera traversal, warms up for 10 s, records per-frame times and
grass metrics, and writes a repeatable report. Two presets exist:
  - **Early preset (`--benchmark-early`)**: uses fixed High-equivalent grass parameters (400
    blades/m², High near/far relevance constants) and representative patch frustum/range culling,
    with no wind animation, distance-density thinning, priority-prefix drawing or quality UI. It
    measures the initial pipeline workload, generation latency, memory/evictions, draw counts and
    frame time without depending on later features.
  - **Final preset (`--benchmark-final`)**: runs the complete feature set with quality High and
    active deterministic zone wind, and is used only for final SC-005 acceptance (T056).
- Benchmark mode constructs a deterministic transient fixture zone containing a synthetic
  100 × 100 m plane assigned a layered grass definition at 400 blades/m² (169 patches), isolated
  from the active project scenario/paint, and the fixed route traverses that meadow.
- A run is rejected (and reported invalid) when it has no frame samples, the reference fixture
  directory is missing/wrong (expected 169 patches at 400 density), no grass patches became
  resident or drew, or cold first-enable latency was not recorded. An empty frame sample is 0%
  within target, never 100%.
- Cold first-enable generation latency is measured to the first frame where the **initial
  visible, eligible patch set** for the opening camera (frustum + range + non-zero density) is
  resident/populated, not the entire meadow (lazy generation may never request distant patches).
- Run the early checkpoint immediately after the basic US1 renderer (T030) before completing
  editor/appearance work, record measurements/decision in `docs/RENDERING_NOTES.md`, and adopt
  compute-generated per-blade/indirect drawing or tune patch caps if measurements justify it.
  Full visual and performance acceptance is reserved for final T056 with the same reference
  configuration and must meet SC-005 (if not, implement the fallback/tuning and retest; a
  recorded fallback decision alone does not satisfy acceptance).
