# Research — Procedural grass rendering

All spec clarifications are resolved; this document records the design decisions that turn the
gameplay description in `spec.md` into an implementable plan that fits Specs 123–128.

## D1. Manifest format 12 and authored storage

**Decision**: Bump `project.manifest` to format **12**. Add an optional `Grass : GrassEffectDto
option` to `LayeredSurfaceDto` and an optional `Wind : WindDto option` to `StagingDto`. Format 11
is rejected; the bundled manifest, fixtures and tests move to 12. No new texture resource, no new
paint-map file and no new paint-map metadata are added.

**Rationale**: Grass settings are authored on a shared shader definition and zone wind is authored
per zone; both must round-trip through symbolic expressions and scenarios. Paint keeps using the
existing four-channel RGBA8 blobs and retained roles, so grass consumes existing data rather than
introducing a parallel paint format. An optional wind field keeps existing staging records compact
while allowing the zero/default wind to be encoded explicitly when authored.

**Alternatives considered**: Storing grass in a separate grass manifest section would split a
surface definition across two places and complicate validation/undo; storing wind on the
environment layer would contradict the clarification that wind is zone-wide; a grass-only paint
map would double the GPU paint resources and break "use the existing four named channels".

## D2. Grass effect model and placement on a layered surface

**Decision**: Add `Grass : GrassEffect option` to `Surface.LayeredSurface`. The effect carries
`Enabled`, six numeric settings (`Density`, `Height`, `Width`, `Curvature`, `Variation`,
`WindResponse`), `MaxSlopeDegrees`, `ColourMode` (`Surface | Tinted | Custom`), `Tint` and
`Custom` colours. Each numeric setting is a `GrassBinding = Constant of float32 | Painted of
channel * zero * full` with explicit numeric endpoints; descending ranges are valid.

A `LayeredSurface` is valid when it has a texture layer, an explicit declaration, a configured
constant scalar binding (for example Roughness/Metallic), or a configured grass effect, so
constant-only grass and scalar-only layered surfaces work without a texture or a channel. Grass is
available on both layered PBR and layered cel definitions; imported base, project base and
texture-blended layered ground are the three ground kinds named by FR-001. `WindowFade`/`Texture`/
`Imported` non-layered definitions cannot carry grass; switching a grass-bearing definition away
from a layered surface is rejected with a diagnostic telling the author to remove grass (disabling
is not sufficient) instead of silently dropping the effect.

`Enabled` lives inside the effect so disabling preserves every setting and the stored paint;
`None` means grass was never configured or was removed. Disabling keeps configured grass settings
as channel consumers (so labels/paint remain authorable and role metadata does not churn), while
rendering skips disabled grass. **Remove grass** is a separate undoable operation that sets
`Grass = None`, releases its channel consumers and preserves stored paint; if grass was the only
layered content (no texture layers/declarations or scalar bindings), it converts the expression
back to the equivalent `Imported` or `Texture` surface so the author is not left with an invalid
layered surface. **Enable grass** on a plain imported/project surface is a direct atomic
operation that creates a layered base with default grass settings and no extra declarations;

**Rationale**: The four named channels, declarations, roles, retained-role validation and paint
target machinery exist only on `LayeredSurface`. Reusing that model gives imported, project and
blended ground the same paint tool with zero new textures (Spec 128 already creates texture-free
layered surfaces). A numeric `GrassBinding` is deliberately narrower than `ScalarBinding`:
grass dimensions/percent controls never have an "original material" value, and descending ranges
must be expressible.

**Alternatives considered**: Putting grass on `Composition` would require duplicating channel
machinery for unlayered surfaces; a single colour union would lose the authored tint/custom colours
when switching modes; `ScalarBinding` with `OriginalMaterial` would add meaningless endpoints.

### Ranges and defaults

Concrete ranges are fixed so validation and editor controls agree:

| Setting | Range | Default |
| --- | --- | --- |
| Density | 0..400 blades/m² (0 allowed) | `Constant 100` |
| Height | 0.02..2.0 m (positive) | `Constant 0.4` |
| Width | 0.005..0.25 m (positive) | `Constant 0.04` |
| Curvature | 0..1 (0–100%) | `Constant 0.25` |
| Variation | 0..1 (0–100%) | `Constant 0.5` |
| WindResponse | 0..1 (0–100%) | `Constant 1.0` |
| MaxSlopeDegrees | 0..90°, default 60° | 60 |
| Tint / Custom | finite RGB in 0..1 | Tint `(1,1,1)`, Custom `(0.25,0.55,0.15)` |

Painted endpoints are both finite and in the setting's range; the zero-coverage endpoint may be
above or below the full-coverage endpoint. Constants use the same range. Missing paint coverage
is zero, so painted settings evaluate their zero endpoint (including a non-zero or descending
endpoint).

**Rationale**: 400 blades/m² is the spec's reference density and the supported limit used by the
root lattice; heights/widths cover the 0.10–0.70 m story while being sane metres; percentages are
normalised 0..1 internally and shown as 0–100% in the editor. A default positive density means
enabling grass immediately shows blades (US1), while zero density still selects no roots.

**Alternatives considered**: Allowing unbounded height/width makes culling bounds and target
performance unbounded; a 0–100 stored percent would diverge from existing normalised scalar
bindings and shader sampling.

## D3. Bounded deterministic grass patches and root stability

**Decision**: Root placement is a CPU-built, GPU-rendered deterministic candidate lattice **split
into bounded patches with lazy residency**, never a full maximum-density allocation per surface:

1. **Placement-relative 3D spatial partition before allocation**: when grass becomes active for a
   placement/submesh, scan local geometry. Clip every non-degenerate triangle against the
   **placement-local XYZ grid** (local cell extents `SpatialCellMetres / scaleAxis` so cells are
   ~8 × 8 × 8 m in world space), triangulating clipped polygons in local space and carrying
   source barycentric/UV mapping; each clipped piece belongs to one cell keyed by
   `(cellX, cellY, cellZ)`. This bounds every orientation and separates vertically stacked
   platforms. Source painting stays local XZ-projected independently. Translation and rigid
   rotation therefore leave the local grid/clipping/roots unchanged and move grass rigidly with
   the ground; only scaling or local geometry changes alter local cell extents/world area and
   regenerate deterministically while retaining world-space density. A vertically authored 100 ×
   100 m local XY plane rotated horizontally partitions into bounded cells, not full-length strips;
   a 100 × 100 m two-triangle plane becomes bounded cell pieces with cell-specific bounds, not
   patches whose bounds cover the whole plane. World-upward/slope eligibility is applied at draw
   time after the placement transform (`MaxSlopeDegrees` included). Build the deterministic
   directory by grouping clipped pieces by 3D cell and packing them into patches bounded by
   `MaxTrianglesPerPatch = 2048` and `MaxRootsPerPatch = 32768`; a split patch keeps the cell's
   bounded bounds. The directory retains the full `ClippedTriangles` array (indexed by patch
   segments; counted in the 16 MiB cap and budgets) so lazy generation and post-eviction
   re-admission regenerate roots without geometry rescans/re-clipping. Cells own half-open local intervals `[min, max)` using
   `floor(localCoord / cellExtent)`; boundary-coplanar triangles (e.g. a ground plane at local
   Y = 0, 8 or −8) belong to exactly one cell, so closed-box clipping cannot duplicate area/candidates.
2. **Deterministic roots**: allocate candidates per clipped sub-triangle on the fixed
   `MaxSupportedDensity = 400` blades/m² lattice using transformed world area × 400 with
   deterministic fractional carry, so candidate identity/priorities are density-independent and
   monotonic; density capacity selects the monotonic priority subset and selection thresholds use
   `density / 400` (FR-005 increasing density never removes existing roots). Within clipped triangle `t` with `n` candidates, candidate `j` gets
   `priority = frac((j + U_triangle) / n)` where `U_triangle` is the normalised top 53 bits of a
   stable 64-bit hash of the clipped triangle's canonical local geometry/UV identity. Root local
   position, normal and UVs use a **separate** deterministic low-discrepancy/stratified sequence
   so priority rank is decorrelated from spatial position. Roots are byte-identical regardless of
   patch residency, generation order, eviction or reload.
3. **Bounded residency and priority lookup**: each resident patch stores compact clipped-triangle
   descriptors, sorted root records and a compact sorted CPU `PriorityLookup : uint16 array`
   where entries are `floor(priority * 65535)`; prefix binary search returns entries
   `<= floor(threshold * 65535)` (including the whole threshold bucket) and the vertex shader
   performs exact rejection — target under ~1 MiB plus ≤64 KiB lookup. Directory metadata, priority
   lookups and GPU buffers are counted in `GrassZonePatchBudgetBytes = 128 MiB` per active zone and
   `GrassGlobalPatchBudgetBytes = 256 MiB` across zones. Background patches are relevant only when
   active/visible/within the quality max range plus blade margin and not provably zero-density;
   generation is capped at `MaxPatchesBuiltPerFrame = 2` / `MaxRootsBuiltPerFrame = 32768`.
4. **Interactive painting and shared-edit activation priority**: patches intersected by the active
   brush/dirty region rank ahead of background patches, and shared edits that make previously
   skipped/uncached grass non-zero (for example constant density zero→positive or enabling grass)
   rank in the same interactive tier for newly non-zero patches in distance order, using
   `MaxInteractivePatchesBuiltPerFrame = 32` / `MaxInteractiveRootsBuiltPerFrame = 1048576`. This
   gives next-frame feedback within the brush area or newly activated region; if a stroke or
   shared activation exceeds the interactive budget, the visible/resident portion updates next
   frame and the rest completes progressively in deterministic brush-distance/distance order ahead
   of background streaming. The spec clarification records this agreement.
5. **Desired-set admission, directory limit and failure**: each frame rank relevant patches
   (brush first, then newly activated shared-edit patches, then distance, then stable key) and
   compute the desired resident set greedily within budget before allocating. Admit a new patch
   only if it is in the desired set (it fits or outranks an existing resident); evict residents
   outside the desired set. A lower-ranked incoming patch that merely fits never evicts a required
   resident, so a stationary camera with demand over budget settles to zero generations/evictions
   until demand changes. Directory allocation is separately capped at
   `GrassDirectoryBudgetBytes = 16 MiB` per placement/submesh (estimated before allocating,
   counted in zone/global budgets). Permanent failures (`LimitExceeded`, `AllocationFailed`) abort
   without partial metadata, keep ground rendering unchanged, report one actionable diagnostic and
   remain failed for the current geometry/scale/grass revision (retry only on geometry/scale/grass
   definition/enabled state, placement/zone reactivation or explicit retry). Temporary budget
   exhaustion (`BudgetBlocked`) records required bytes, reports one diagnostic and makes no
   per-frame allocation attempt; it retries automatically when sufficient zone/global budget
   becomes available (e.g. another zone unloads or resident patches are evicted/released) so grass
   is not permanently suppressed by transient pressure. Patch allocation/upload failure releases
   partial buffers, skips with a diagnostic and retries later; budgets are never exceeded.
6. **Unpainted skip**: before generating a patch, compute the maximum possible density threshold
   for it. Constant zero, painted maximal endpoint zero, or a painted binding whose zero endpoint
   is zero with no map/zero coverage for that channel across the cell footprint selects no roots,
   so the patch is not generated or stored.

At draw time a root is included when
`priority < clamp(desiredDensity / 400, 0, 1) * qualityDensityScale * distanceDensityFactor`
(computed from the evaluated density binding at the root). Increasing density raises the threshold
and retains every already-selected root while adding higher-priority ones; zero density selects
none. Height, width, curvature, colour, wind, quality and camera distance never move a root.
Rebuild happens only on geometry or placement **scale** change, after release, or re-enable;
translation/rigid rotation reuse local roots and update only transforms/world bounds.

**Rationale**: Bounded lazy patches remove the "generate millions of roots for a surface the
artist has only partly painted" failure mode, make peak grass memory explicit and evictable, and
keep first-enable cost proportional to relevant visible patches. Per-triangle priority selection
has expected error bounded well below the 5% tolerance for a 10 × 10 m plot even on highly
tessellated meshes; this is validated across two-large-triangle, thousands-small-regular,
irregular, mixed-size and partially painted meshes rather than assumed. Root records reference
descriptors instead of storing world positions/normals/UVs, preserving exact normals for the
60°/61° slope edge case. GPU blades are still generated from roots, and compute-driven generation
+ indirect draw remains a documented fallback if the early performance checkpoint shows CPU patch
building or vertex work dominating.

**Alternatives considered**: Fully resident max-density lattices were rejected — 100 × 100 m at
400 blades/m² alone is 64 MB of roots and 1 km² is 6.4 GB, even when unpainted. Per-patch random
regeneration was rejected because roots would reshuffle on eviction/reload. A GPU compute
root-generation pass remains a fallback/alternative if measurements justify it, but primary
patches are CPU-baked, deterministic, headlessly testable and bounded; recomputing all visible
roots per frame risks stability and first-frame latency.

## D4. GPU blade generation, shading and ground colour

**Decision**: Grass is an opaque, depth-tested, depth-written, double-sided (cull none) separate
instanced draw pass using a shared procedural blade template (small vertex/index buffer) and one
instance per patch-prefix root. The vertex shader reads the root record and triangle descriptor,
computes the root's local/world position, UVs and normal, evaluates the grass bindings from paint
coverage, applies slope eligibility, density/quality/distance selection, resting orientation,
curvature, variation, wind and LOD width/height compensation, and expands the blade template into
tapered blade vertices. Because instanced vertex shaders run per vertex, this shared root/blade
math is executed for each blade vertex (the template is kept small, 8 vertices/6 triangles); the
early performance checkpoint measures vertex cost and compute-generated per-blade bundles plus
indirect drawing is the retained fallback if it dominates. The fragment shader evaluates the ground's blended albedo at the root
(shared helper from `common/layered-material.glsl`), applies Surface/Tinted/Custom colour, a darker
root → lighter tip gradient, soft stylised lighting using the root surface normal, and warm
backlight; it does not alter the ground shader or its output.

Two grass fragment shaders mirror the existing layered sampler layouts (PBR 11 samplers, cel 7);
they reuse the existing `PaintStore.LayeredBinding` and layered material uniform block, plus a
grass uniform block. The paint map is bound to a vertex-stage sampler at the root; no dedicated
grass texture is required (shared zero-coverage sampler and neutral layer arrays are used when no
map exists). Root/ground shading data is reused rather than re-derived from imported material
parameters.

**Rationale**: Generating blade vertices on the GPU from a compact root instance is the agreed
GPU-generated direction and keeps blade shape/curvature/variation/wind resolution-independent.
Reusing the layered albedo evaluation guarantees FR-006's surface colour matches the ground
(including imported factors and texture blends) and keeps the ground shader's own output unchanged.

**Alternatives considered**: CPU blade meshes would need millions of vertices and break the 60 FPS
target; a separate grass texture/sampler set would violate "no dedicated grass texture" and the
sampler budget; a blended/alpha-tested grass pass would violate opaque double-sided blades and add
sorting/alpha edge problems.

## D5. Distance detail and global grass quality

**Decision**: Add a global runtime `GrassQuality` enum `Low | Medium | High | Ultra` on
`GameplayState`, defaulting to `High`, edited in the Misc panel, not persisted (the spec's
persistence list names zone wind, shared settings and placement paint, not quality). Each quality
level supplies a near/full-detail density scale, a near radius and a maximum range, which also
determine which lazy patches are relevant/generated:

| Quality | Density scale | Near radius | Max range |
| --- | --- | --- | --- |
| Low | 0.25 | 8 m | 30 m |
| Medium | 0.5 | 12 m | 50 m |
| High | 1.0 | 16 m | 75 m |
| Ultra | 1.0 | 24 m | 110 m |

The distance factor is 1 inside the near radius and decreases smoothly (smoothstep) to 0 at the
maximum range. Selected roots are widened by `clamp(1 / sqrt(distanceFactor), 1, 3)` to preserve
apparent coverage while thinning, and near the far end blade height shrinks and colour blends
toward the supporting ground so blades fade into the ground without a pop. Patch draw prefixes use
a conservative nearest-distance threshold; the vertex shader applies the exact per-root distance.
Spatial-cell patches are frustum-culled with bounds expanded by the maximum blade height,
curvature and wind bend, so a root outside the frustum whose tip enters the view is still drawn
and neighbouring patch boundaries never clip tips. Per-root frustum culling is not used.

**Rationale**: Higher levels retain more roots near the camera and/or keep them visible farther
away, satisfying FR-009. Because selection only raises/lowers the priority threshold, switching
quality preserves authored density, paint and the identity/positions of retained roots. Continuous
per-root distance avoids distance bands and camera-movement reshuffling. The High row plus
expanded-bounds patch culling and bounded patch residency give the headroom for the 60 FPS target in the benchmark meadow.

**Alternatives considered**: Per-root CPU LOD rebuilds would reshuffle roots and stall frames;
discrete LOD shells would create visible bands; always rendering all 4M candidates in range would
make High/Ultra and far views too expensive.

## D6. Zone wind authoring, persistence and gust model

**Decision**: Add `WindSettings = { DirectionDegrees : float32; SpeedMetresPerSecond : float32;
Strength : float32 }` to `Zone`, `ZoneStaging`, `ZoneTemplate`, `ZoneContents`, scenario
capture/restore/equality and `StagingDto`/`WindDto`. Defaults are direction `0°` (+X),
speed `1.0 m/s`, strength `0.0` (no motion). Ranges: direction finite `0..360`, speed finite
`0..20`, strength finite `0..1` (shown 0–100%). Editing is a `SetWind` undoable zone command
alongside `SetLight`/`SetSkydome`, with the Inspector's live draft/preview pattern.

The wind is evaluated in the grass vertex shader as a deterministic world-space function of zone
direction/speed/strength, a global `WindTime` and world XZ: broad directional gusts (phase travels
along `dot(worldXZ, direction) - speed * time`, so reversing direction reverses propagation and
increasing speed makes gusts cross faster), a smaller local movement term and subtle tip flutter.
Bend amplitude is anchored at the root (zero displacement at the base, quadratic growth toward the
tip), scaled by zone strength and the root's evaluated `WindResponse`. Zero zone strength or zero
`WindResponse` yields zero displacement. Gusts use world position only, so equally exposed adjacent
surfaces in one zone share them; the second zone keeps its own parameters.

**Rationale**: Zone-level wind matches the clarification and lets two shaders/patches share gusts
without per-shader duplication. Persisting wind in staging covers registration, fork, streaming,
manifest round-trip and playback without a new state container. A deterministic world-space
function makes editor/playback agree at matched wind time and prevents seams across placements.

**Alternatives considered**: Per-shader wind settings would duplicate authoring and break shared
gusts across different shaders; per-placement phase would create seams; storing wind on the layer
or editor state would not round-trip per zone.

## D7. Paint, role and requirements integration

**Decision**: Extend `PaintRoles.ChannelConsumer` with `GrassSetting of slot * setting *
zero * full` and include all configured grass Painted settings (for both PBR and cel layered
definitions) in consumer enumeration. A grass setting therefore makes its referenced declared
channel paintable, appears in target channel summaries/Inspector/PaintTool warnings, and is
validated like existing consumers (declaration must exist, roles unchanged). The paint map
fixture, brush, erase, Blend/Independent arithmetic, roles, dirty uploads, undo patches, damage and
Retry/Reset behaviour are unchanged.

`PaintRequirements` must collect grass binding pairs for every grass-bearing layered slice —
including texture-only/imported/project-base slices that resolve to a base or texture technique,
and map-less slices using the empty paint key and shared zero-coverage sampler — for both PBR and
cel. Damaged paint keeps its `Damaged` state and diagnostic presentation; grass is suppressed and
is never drawn from missing/damaged data as if coverage were recovered. A missing map is zero
coverage, so painted settings use their zero endpoints; constants and non-zero zero endpoints still
apply on first stroke, undo and Reset Paint.

**Rationale**: This is the only way grass reuses the existing paint tool without a new mode,
while ensuring the ground and grass agree on coverage and that grass works before any paint map
exists (US1's constant-density case and US2's channel-consumer cases).

**Alternatives considered**: A separate grass paint lookup would ignore Blend/Independent roles
and duplicate validation; requiring a map before grass rendering would break constant density and
map-less parameter evaluation; treating damaged paint as zero would violate FR-011.

## D8. Zone grass batch, GPU lifetime and draw path

**Decision**: Add `world/GrassBatch.fs` (mirroring `EnvironmentBatch`) owned by each `Zone`, plus
generic GPU helpers in `render/Grass.fs` and pipeline creation in `render/Gpu.fs`. `GrassBatch`
manages a bounded per-zone patch cache over placement/submesh **8 m spatial-cell patch
directories** with the `PriorityLookup` retained per resident patch:

- **Directory build, ownership and limits**: on grass enable/residency/scale/geometry change,
  estimate directory size including the retained `ClippedTriangles` array, descriptors and
  segments;
  `LimitExceeded`/`AllocationFailed` are permanent for the revision with one actionable diagnostic,
  while `BudgetBlocked` retries automatically once sufficient budget is available without
  per-frame allocation attempts. Otherwise clip triangles into 8 × 8 × 8 m
  placement-local XYZ cells with half-open exclusive cell ownership (boundary-coplanar triangles
  owned by one cell only) and pack each cell into bounded patches with cell-specific bounds and
  clipped-triangle/candidate segments. Paint projection remains local XZ. Translation/rigid
  rotation reuse the local directory/roots and update only transforms/world bounds; scaling
  regenerates world-area allocations deterministically while keeping world-space density. Directories and resident patches
are counted against the explicit zone/global budgets (128 MiB/256 MiB); a directory is rebuilt
deterministically when its placement becomes relevant again.
- **Lazy residency**: each frame, find directories/patches intersecting the camera's relevant
range (quality max range plus blade-extent margin, frustum-aware, active/visible placements).
Skip patches whose maximum possible density is zero (constant zero, painted maximum endpoint zero,
or zero endpoint zero with no map/zero coverage over the patch footprint). Request missing
relevant patches in distance order, generate/upload at most the per-frame patch/root caps, and
keep resident patches whose settings/paint/wind change updated next frame without rebuild.
- **Budget, desired-set admission and failure**: compute the ranked desired resident set
(interactive brush first, then distance, then stable key) greedily within
`GrassZonePatchBudgetBytes`/`GrassGlobalPatchBudgetBytes` before allocating; admit only desired
patches and evict residents outside the desired set, so stationary over-budget demand converges to
zero generation/eviction churn. Never exceed budget; allocation/upload failure releases partial
buffers and skips with a diagnostic. Root position copies are discarded after upload; the compact
CPU priority lookup (floor-rounded, inclusive threshold bucket) and directory metadata are
retained and budgeted.
- **Interactive painting and activating edits**: stroke/brush dirty regions mark intersecting
patches as highest priority, and shared edits activating previously skipped/uncached grass mark
newly non-zero patches in the same interactive tier (distance order); both use the interactive
caps so uncached patches appear/update by the next displayed frame within budget, with excess
patches completing progressively ahead of background streaming. Background streaming uses the
normal caps and desired-set admission.
- **Lifecycle**: release directories/patches when a placement is removed, a layer is
unloaded/inactive, an asset leaves residency, grass is disabled/removed, or the transform/geometry
changes; hidden placements draw nothing. Restoring/re-enabling rebuilds identical roots.
- **Gather/upload/draw**: per frame, gather visible resident patch roots into pre-sized reusable
staging (no steady-state allocations), compute sorted-priority prefix counts from the current
density maximum endpoint/quality/distance, upload changed patch buffers, and release evicted
patches. Drawing happens after opaque environment/actors and before transparents: bind the grass
PBR/cel pipeline, the existing layered ground binding (shared sampler assembly), the vertex
splat sampler and grass uniforms, then draw the patch prefix with the shared blade template.

`GameplayState` owns runtime `WindTime` and `GrassQuality`. `GameplayScreen.renderScene` calls
grass sync/gather/upload/draw with the active zone's wind, frustum, camera, quality and wind time,
and records patch resident bytes/eviction/build diagnostics for the early performance checkpoint.

**Rationale**: Spatial-cell patches and per-patch lazy residency directly answer the
resource-budget risk: unpainted landscapes skip patches, partial painting on a huge imported
landscape touches only the painted cells' bounded patches, and peak memory is explicit and
evictable with a stationary over-budget demand settling without churn. Keeping a per-zone batch matches existing static-scene ownership/release; hidden,
unloaded or removed surfaces produce no detached grass. Settings/paint/wind/quality changes do not
rebuild resident patches and update next frame; new patch generation is deterministic and
budgeted (a small surface builds in the first frame; large terrains fill progressively within
caps). The early performance checkpoint measures generation latency, memory, frame time and draw
counts before editor/appearance work; compute-driven generation plus indirect drawing remains the
fallback if measurements justify it.

**Alternatives considered**: Fully resident per-surface lattices were rejected (64 MB for the
100 × 100 m reference and gigabytes for larger terrain, even unpainted). Rebuilding on every draw
would stall and reshuffle nothing but cost too much; per-frame compute generation was kept as the
measured fallback rather than assumed; putting grass state on each placement/renderer would mix
paint ownership with GPU buffers and complicate streaming ownership.

## D9. Editor and MCP surface

**Decision**: Extend `SurfaceEditor` with three distinct grass operations: **Enable** (render
using current settings), **Disable** (stop rendering, retain settings/paint), and **Remove** (drop
the configuration, release its channel consumers and preserve stored paint, undoably).
`Enable grass` on a plain imported/project shared surface is a direct atomic operation creating a
layered surface with the existing base (`ImportedBase`, or `ProjectBase` for a project-texture
surface), `Grass.defaultEffect` and **no added channel declarations** (it does not reuse
`initialLayered`'s implicit Red declaration). `Remove grass` removes `Grass`; if grass was the
only reason the surface was layered (no texture layers, declarations, roughness/metallic
bindings), it also converts the expression back to the equivalent `Imported`/`Texture` surface;
otherwise the layered surface remains. The operation is one undoable shared edit; stored paint
and retained roles remain on targets. Add constant/painted controls with units/ranges for the six
numeric settings, max-slope (default 60°) and colour mode/tint/custom pickers. `Inspector` lists
channel consumers via `PaintRoles` and gains zone Wind preview/commit via `SetWind`. `PaintTool`
active channels and Blend warnings follow consumers. `MiscPanel` gets the global quality combo.
`Selection`/`ShaderLibrary` reject surface switches that would drop grass; the diagnostic says to
remove grass (disabling alone is not sufficient). MCP shares the same validation paths.

**Rationale**: Reusing the existing composition editor, consumer summaries and zone-level
Inspector patterns avoids a new grass panel or paint mode and keeps undo/preview/validation
consistent across editor and MCP.

**Alternatives considered**: A separate grass editor window would duplicate the shared shader
controls and risk diverging validation; non-undoable wind writes would violate edit history
requirements.

## D10. Validation, failure modes and compatibility

**Decision**: `Surface.validateLayeredSurface` validates the grass effect (ranges, finite values,
declared-channel references, colour values) and `ShaderLibrary.tryEdit` refuses a surface switch
away from layered while grass is configured with an actionable "remove grass" diagnostic. `Remove grass` is a first-class undoable operation that releases consumers and
converts a grass-only layered surface back to its equivalent imported/texture expression while
preserving stored paint. `GrassBatch` suppresses grass when the resolved technique is
`StaticDiagnostic`, paint is damaged, the surface is inactive/ineligible, or the material is
non-opaque. Existing shared-edit, assignment, undo/redo, external reload, scenario registration
and paint-role validation remain the single gate; rejected edits preserve settings, paint,
history and files. The bundled manifest and fixtures move to format 12; format 11 is rejected
rather than migrated.

**Rationale**: Grass must not create a second validation path. Putting effect validation in the
pure surface model and reuse of diagnostic/damaged presentation guarantees rejection and recovery
semantics match Spec 128.

**Alternatives considered**: Silently dropping grass on a surface switch would lose authored work;
accepting target-unavailable/damaged data would violate FR-011; a format migration from 11 would
add scope beyond this feature and conflict with the project's existing version-gate practice.

## D11. Testing, shader binaries and performance validation

**Decision**: Headless unit tests cover grass validation/ranges/defaults, binding evaluation
(including descending ranges and missing-map zero endpoints), deterministic patch directory/root
generation (area distribution, density selection at 0/100/400 across equivalent surfaces with two
large triangles, thousands of small regular triangles, irregular tessellation, mixed triangle
sizes and partial painted coverage — checking total density and spatial distribution; priority
normalisation/decorrelation; floor-rounded `PriorityLookup` inclusive-bucket prefix with exact
vertex rejection; stability after eviction/reload; slope 60/61/upward/degenerate; placement-relative
local-grid translation/rigid-rotation pattern stability and scale world-density regeneration;
patch prefix), patch budgets/eviction order/allocation
failure/unpainted skip/generation caps, quality/distance math, wind math and validation, paint
consumer/channel summaries, requirements collection, format 12 round-trip and wind undo/scenario
round-trip. GPU/pipeline tests use the existing stand-in GPU binding pattern or an SDL3 device
where available. New shader sources are compiled with `glslc -Ishaders` and their `.spv` binaries
compared in the same way as Spec 128.

**Benchmark mode and early performance checkpoint**: add an explicit benchmark mode
(`state/Benchmark.fs` + `Shell.fs`) that disables the 60 FPS software limiter, applies the
reference window/present conditions, drives the fixed 10 s warm-up + 60 s camera traversal,
records per-frame metrics and writes a report. `--benchmark-early` uses fixed High-equivalent
grass parameters and representative patch frustum/range culling without wind animation,
distance-density thinning, priority-prefix drawing or quality UI, so it depends only on US1;
`--benchmark-final` runs the complete feature set for final SC-005 acceptance. Cold first-enable
latency is measured to the first frame where the **initial visible, eligible patch set** for the
opening camera (frustum + range + non-zero density) is resident/populated — not the entire
meadow, which lazy generation may never request. Recorded system: Arch Linux, 12th Gen Intel
Core i5-1235U, NVIDIA GeForce MX550 2 GB driver 620.85.02 as reference GPU; integrated Intel Iris
Xe/Mesa 26.3.2 noted as fallback. Run `--benchmark-early` immediately after the basic US1
renderer (before editor/appearance work) and record directory/build latency, cold first-enable
latency, resident memory/evictions, draw counts and frame time; if CPU generation/vertex work
dominates, implement the compute-generated per-blade/indirect-draw fallback or tune caps and
retest. Final SC-005 acceptance requires the 60 FPS/95% target to pass with `--benchmark-final`
using the same configuration; a recorded fallback decision alone does not satisfy acceptance.

**Rationale**: The root/priority/LOD/wind rules are pure and can be asserted without a window,
matching the project's spec-first, headless-testing culture. Shader binary comparison prevents
source/binary drift and the benchmark records the reference system required by SC-005.

**Alternatives considered**: Testing only by visual inspection cannot prove stability, density
tolerance or slope boundaries; omitting shader binary checks has caused drift in prior shader
specs.
