# Data Model — Procedural grass rendering

This model sits on top of Specs 123–128 (`Surface.LayeredSurface`, `SplatMap`, `ShaderLibrary`,
paint targets, zones and scenario staging). Grass adds no new paint map, texture resource or
per-placement persistence beyond what already exists. Grass attaches to the shared layered surface
representation: imported and project-textured ground are its imported-base/project-base cases and
texture-blended ground is its texture-layer case; plain shared shaders are converted to layered
surfaces (Spec 128 allows texture-free layered surfaces).

## 1. Grass effect (authored, shared)

### GrassBinding

```text
GrassBinding =
    | Constant of value : float32
    | Painted of channel : PaintChannel * zero : float32 * full : float32
```

- `Constant` applies one finite value everywhere.
- `Painted` reads raw channel coverage `w` at the root and evaluates
  `zero + w * (full - zero)`. `zero` is the zero-coverage endpoint (the endpoint used when there
  is no map or the map gives zero coverage); `full` is the full-coverage endpoint. Either endpoint
  may be numerically larger than the other (`zero > full` is a valid descending range). Equal
  endpoints are valid.
- A painted binding requires its `channel` to be an effective declaration on the same
  `LayeredSurface`. Reading coverage does not change stored map bytes or roles.
- Both endpoints and constants must be finite and within the setting's range. `NaN`/infinity or
  out-of-range values are rejected with the setting name (and endpoint) in the diagnostic.

### GrassSetting / ranges

The six produced/consumed numeric settings are:

| Setting | Range | Units shown | Default | Constant zero allowed |
| --- | --- | --- | --- | --- |
| `Density` | 0..400 | blades/m² | `Constant 100` | yes (zero means no blades) |
| `Height` | 0.02..2.0 | m | `Constant 0.4` | no (must be positive) |
| `Width` | 0.005..0.25 | m | `Constant 0.04` | no (must be positive) |
| `Curvature` | 0..1 | 0–100% | `Constant 0.25` | yes |
| `Variation` | 0..1 | 0–100% | `Constant 0.5` | yes |
| `WindResponse` | 0..1 | 0–100% | `Constant 1.0` | yes |

Percent-valued settings (and their painted endpoints) are stored and manifested as normalised
0..1 values and displayed as 0–100% in the editor. `MaxSupportedDensity = 400` blades/m² is the
shared constant used by the root lattice and the editor density range.

### GrassColourMode and grass colours

```text
GrassColourMode = Surface | Tinted | Custom
```

- `Surface`: grass colour is the ground's blended albedo at the root before lighting, including
  imported-base material factors and any enabled texture layers.
- `Tinted`: `surfaceAlbedo * Tint`.
- `Custom`: `Custom` colour independent of the ground.
- `Tint` and `Custom` are finite RGB values in `0..1`; both are stored so switching modes does
  not erase the author's previous colour. Defaults are tint `(1,1,1)` and custom
  `(0.25,0.55,0.15)`.

### GrassEffect

```text
GrassEffect =
    { Enabled : bool
      Density : GrassBinding
      Height : GrassBinding
      Width : GrassBinding
      Curvature : GrassBinding
      Variation : GrassBinding
      WindResponse : GrassBinding
      MaxSlopeDegrees : float32        # 0..90, default 60
      ColourMode : GrassColourMode
      Tint : Vector3
      Custom : Vector3 }
```

`GrassEffect` is stored as `LayeredSurface.Grass : GrassEffect option`.

- `None`: grass was never configured or was removed; no grass consumers and no grass rendering.
- `Some { Enabled = false; ... }`: grass configured but disabled. All settings, the ground
  surface and stored paint are preserved. The effect's painted settings still count as channel
  consumers (so labels and paint remain available and role metadata is stable), but grass is not
  drawn.
- `Some { Enabled = true; ... }`: grass is drawn on eligible surfaces.
- **Enable** on a plain imported/project shared surface is a direct atomic operation that creates
  a layered surface with the existing base (`ImportedBase`, or `ProjectBase` for a project
  texture), `Grass.defaultEffect` and **no added channel declarations**. It does not reuse the
  generic `initialLayered` implicit Red declaration.
- **Disable** toggles `Enabled = false` only, keeping settings and stored paint.
- **Remove** sets `Grass = None`, releases its channel consumers and preserves stored paint and
  retained roles. If grass was the only reason the surface was layered (no texture layers, no
  declarations and no scalar bindings), the edit also converts the expression back to the
  equivalent `Imported` or `Texture` surface; otherwise the layered surface remains. Remove is one
  undoable shared edit and restores everything on undo.
- `MaxSlopeDegrees` defaults to 60 and is a per-definition constant (not painted).
- The effect is available on layered PBR and layered cel definitions. Switching away from a
  layered surface while `Grass.IsSome` is rejected with a diagnostic telling the author to **remove**
  grass (disabling alone is not sufficient); removal performs the conversion.
- A layered surface requires at least one texture layer, one explicit declaration, one configured
  scalar binding (for example constant Roughness/Metallic) or a configured grass effect; this
  permits constant-only grass and scalar-only layered surfaces on an imported or project base with
  no texture or channel.

### Validation

`Surface.validateLayeredSurface` delegates grass validation to `core/Grass.fs`:

- every numeric value/endpoint is finite and within its range;
- every painted binding references an effective declaration on the same surface (label/channel
  diagnostic names the grass setting);
- `MaxSlopeDegrees` is finite and in `0..90`;
- tint/custom RGB components are finite and in `0..1`;
- duplicate/unknown declarations, invalid texture roles and surfaces remain governed by Spec 128;
- a non-layered surface cannot carry grass (enforced by the type and the switch guard).

## 2. Zone wind (authored, per zone)

```text
WindSettings =
    { DirectionDegrees : float32      # finite 0..360; 0 = +X, direction = (cos, 0, sin)
      SpeedMetresPerSecond : float32  # finite 0..20
      Strength : float32 }            # finite 0..1 (shown 0–100%)
```

Default: `{ DirectionDegrees = 0; SpeedMetresPerSecond = 1.0; Strength = 0.0 }` (no motion).
Validation rejects non-finite/out-of-range values with the field name and range; editor/undo
refuse the edit and preserve accepted values. `Strength = 0` stops all grass motion in the zone.
`WindSettings` is stored on `Zone.Wind`, captured in `ZoneStaging.Wind` (scenario capture/restore,
staging equality, `ZoneContents`, zone creation/defaults) and encoded as `WindDto` in the manifest.

## 3. Global grass quality and distance detail (runtime)

```text
GrassQuality = Low | Medium | High | Ultra
```

`GameplayState.GrassQuality` is runtime-only (default `High`), changed in the Misc panel. It is
not authored project data and not persisted. Quality parameters:

| Quality | Near density scale | Near radius | Max range |
| --- | --- | --- | --- |
| Low | 0.25 | 8 m | 30 m |
| Medium | 0.5 | 12 m | 50 m |
| High | 1.0 | 16 m | 75 m |
| Ultra | 1.0 | 24 m | 110 m |

For a root at camera distance `d`:

```text
distanceFactor(d) = clamp(1 - smoothstep(nearRadius, maxRange, d), 0, 1)
selectionThreshold = clamp(desiredDensity / 400, 0, 1)
                   * qualityDensityScale
                   * distanceFactor(d)
```

- The root is drawn when `priority < selectionThreshold`. Because priority is fixed per root,
  changing quality/distance only adds/removes roots; retained roots keep their positions.
- Width compensation while thinning: `clamp(1 / sqrt(distanceFactor), 1, 3)`. Near the far end the
  blade height shrinks and colour blends toward the ground so the field fades into the ground
  without a pop.
- Spatial-cell patch culling bounds are expanded by the conservative maximum blade extent (height,
  curvature and wind bend + width). No per-root frustum culling is used, so blade tips extending
  into view from roots outside the frame are never clipped.

`GameplayState.WindTime : float32` is runtime time advanced by frame delta for both editing and
playback; matched wind time gives identical motion in editor and playback.

## 4. Bounded grass patches and GPU render data (runtime only, not persisted)

### Patch limits and budgets

```text
MaxSupportedDensity = 400 blades/m²
SpatialCellMetres = 8                      # placement-relative local XYZ cell (~8 × 8 × 8 m world)
GrassDirectoryBudgetBytes = 16 MiB         # per placement/submesh directory allocation cap
MaxTrianglesPerPatch = 2048
MaxRootsPerPatch = 32768
GrassZonePatchBudgetBytes = 128 MiB      # per active zone (GPU buffers + CPU priority lookup + directory metadata)
GrassGlobalPatchBudgetBytes = 256 MiB    # across zones
MaxPatchesBuiltPerFrame = 2              # background streaming
MaxRootsBuiltPerFrame = 32768
MaxInteractivePatchesBuiltPerFrame = 32  # active brush / next-frame feedback
MaxInteractiveRootsBuiltPerFrame = 1048576
```

A resident patch is bounded to under ~1 MiB (≤32,768 roots × 16 B + ≤2,048
descriptors) plus its compact CPU priority lookup (≤32,768 × 2 B = 64 KiB of quantised
priorities, floor-rounded and searched with an inclusive threshold bucket so no valid root is excluded; the vertex shader performs exact rejection).
Root position data CPU copies are discarded after upload; the priority lookup and patch-directory
metadata are retained and counted in the budget. Budgets/limits are explicit constants in
`core/Grass.fs` and are asserted in tests.

### GrassTriangle (descriptor)

Triangles of a grass-bearing submesh are clipped to a **placement-relative local XYZ spatial
grid** before candidate generation. Cell extents along local X/Y/Z are
`SpatialCellMetres / scaleX`, `/ scaleY`, `/ scaleZ` (world lengths of the transformed local
basis axes), so cells are ~8 × 8 × 8 m in world space. Every surface orientation is bounded and
vertically stacked platforms separated along any local axis (for example two horizontal
platforms 100 m apart in local Z) occupy different cells and never share a patch. Cells own
**half-open local intervals `[min, max)`** per axis (`floor(localCoord / cellExtent)`): a plane
coplanar with a boundary (local Y = 0, 8 or −8) is owned by exactly one cell (cellY 0, 1 or −1),
so closed-box clipping cannot duplicate boundary triangles and total clipped area/candidate count
is conserved. A vertically authored local XY plane rotated horizontally partitions in local XYZ
into bounded cells, not full-length XZ strips. Paint/splat UV and metric remain the existing placement-local XZ
projection, independent of this partition. Each clipped polygon is triangulated into descriptor
sub-triangles that retain local positions, the source geometric normal and imported UVs (each
clipped vertex carries its source-triangle barycentric/UV mapping, so root local position/UV are
interpolated exactly on the original surface).

```text
GrassTriangle =
    { P0, P1, P2 : Vector3    # local-space positions of the clipped sub-triangle
      N : Vector3             # source local triangle normal (geometric normal)
      UV0, UV1, UV2 : Vector2 # imported UVs interpolated onto clipped vertices
      WorldArea : float32 }   # used only during allocation (not necessarily stored)
```

- Degenerate/zero-world-area triangles are excluded at directory build. World-upward
  (`worldNormal.y > 0`), vertical/underside and `MaxSlopeDegrees` eligibility are applied at draw
  time from the transformed normal, so translating/rotating a placement moves existing roots with
  the ground and a face changing eligibility never moves roots.
- Clipping partitions every triangle spatially into placement-local XYZ cells before allocation,
  so a 100 × 100 m two-triangle plane becomes bounded ~8 × 8 × 8 m cell pieces rather than 123
  patches all covering the whole plane, a vertically authored local XY plane rotated horizontally
  stays bounded, and vertically stacked surfaces stay in separate cells. Root candidate areas and
  priorities are computed on the clipped pieces from world area; patch bounds come from the
  clipped cell geometry transformed by the placement and are geographically bounded. Translation
  and rigid rotation leave local clipping/roots unchanged; scaling changes local cell extents/
  world area and regenerates deterministically while preserving world-space density.
- `MaxSlopeDegrees` is applied at draw time from the stored normal, not at build time. Raising
  the limit exposes existing candidates without rebuilding or repainting; the default 60° admits
  a 60° face and excludes a 61° face (with a small floating tolerance around the limit).

### GrassRoot (instance record)

```text
GrassRoot =
    { TriangleIndex : index into the resident patch's descriptor buffer
      BaryU, BaryV : barycentric coordinates (root inside the triangle)
      Priority : float32 }       # priority in [0,1), sorted ascending within a patch
```

- Local position = barycentric interpolation of `P0/P1/P2`; local normal = `N` (triangle normal,
  not interpolated vertex normals); imported UV = barycentric interpolation of UVs; splat UV and
  metric are derived from local XZ and the placement's map footprint/layer conventions exactly as
  in `layered.vert`.
- Candidate allocation always uses the fixed maximum-density lattice (`MaxSupportedDensity =
  400`) with deterministic fractional carry, so candidate `j` identity, spatial position and
  normalised priority never change with authored density. A source's density capacity rounds up to
  the next fixed rung and limits root generation to the monotonic subset with
  `priority <= capacity / 400`; the CPU prefix and vertex-shader selection thresholds remain
  `density / 400`. Increasing density or crossing a capacity rung therefore only adds roots and
  never removes existing ones, and density edits never rebuild the directory. Crossing a rung
  extends patches progressively while old resident roots stay visible first.
- `Priority` per clipped triangle `t` with `n` candidates: `U_triangle = normalised top 53 bits
  of a stable 64-bit hash of the clipped triangle's canonical local geometry/UV identity`;
  `priority = frac((j + U_triangle) / n)` for candidate `j`. The barycentric spatial sample uses
  a separate deterministic low-discrepancy sequence seeded independently, so priority rank is
  decorrelated from spatial position. Selection error per clipped triangle is under one
  candidate; density tests cover two-large-triangle, thousands-small-regular, irregular,
  mixed-size and partially painted equivalent surfaces (total density and spatial distribution).
- Roots are immutable for a local geometry/scale/spatial-cell directory; the same local
  cell/clipped-triangle/candidate `j` produces identical local position, normal, UV and priority
  regardless of patch residency, eviction, reload or generation order. Translation/rigid rotation
  reuse the local directory/roots and update only transform/world bounds; a placement **scale**
  change or local geometry change rebuilds the directory and patches deterministically
  (world area/local cell extents re-evaluated; world-space density retained).
- Increasing density always retains existing roots and adds others up to the supported limit
  (monotonic across capacity rungs and fractional small-triangle allocation); density changes
  never rebuild the directory, and crossing a capacity rung extends patches progressively while
  old residents stay visible. Height/width/curvature/colour/wind/quality changes never change root
  positions. Zero density selects no roots. CPU root records are discarded after GPU upload; only
  the root count and compact priority lookup remain resident and counted in the budget.

### GrassPatchDirectory, GrassPatch and residency

```text
GrassPatchSegment =
    { ClippedTriangle : index into the directory's retained ClippedTriangles array
      CandidateStart : int; CandidateCount : int }

GrassPatchDescriptor =
    { Index : int
      CellX, CellY, CellZ : int      # placement-local 3D cell (~8 m in world)
      WorldBounds : Bounds           # clipped cell geometry transformed by placement
      LocalBounds : Bounds
      Segments : GrassPatchSegment array   # reference directory.ClippedTriangles
      RootCount : int
      TriangleCount : int }

DirectoryFailure =
    | LimitExceeded of reason : string      # permanent for current geometry/scale/grass revision
    | AllocationFailed of reason : string   # permanent for current revision
    | BudgetBlocked of reason : string * requiredBytes : int64
                                            # temporary: auto-retry when budget suffices

GrassPatchDirectory =              # one grass-bearing placement + submesh
    { PlacementKey : zoned entity/part identity + submesh index
      Transform : Matrix4x4
      GeometryRevision : asset revision / submesh identity
      MaxDensity : float32                     # full candidate lattice density (MaxSupportedDensity = 400)
      ClippedTriangles : GrassTriangle array   # retained clipped descriptors, indexed by segments
      TriangleHashes : uint64 array            # cached deterministic per-clipped-triangle hash
      EstimatedBytes : int64                  # GPU + CPU clipped descriptors, hashes, patch descriptors/segments
      Failure : DirectoryFailure option
      Patches : GrassPatchDescriptor array }

GrassPatch =                       # one resident patch of a directory
    { DirectoryKey : patch key (placement/submesh + patch index)
      Start : int; Count : int     # GPU root records, sorted ascending by priority
      PriorityLookup : uint16 array  # sorted floor(priority*65535); inclusive threshold bucket
      PriorityMax : float32
      WorldBounds : Bounds         # expanded by conservative blade extent for culling
      Descriptors : GPU buffer
      Roots : GPU buffer
      Bytes : int64                # GPU buffers + priority lookup, counted against budgets
      Resident : bool }
```

Directory building and lifetime:

1. **Placement-relative 3D spatial partition**: clip each triangle against the placement-local XYZ
   grid (cell extents `SpatialCellMetres / scaleAxis`; conservative local 3D cell clipping,
   triangulating clipped polygons with source barycentric/UV mapping). Cell keys are
   `(CellX, CellY, CellZ)`; paint/splat projection stays local XZ independently. Each cell has
   bounded local/world bounds; patches within a cell are packed up to
   `MaxTrianglesPerPatch`/`MaxRootsPerPatch` and never span cells. A patch split by root count
   retains bounded cell bounds, so painting/culling a small area touches only that cell's patches,
   not the whole source triangle; a vertically authored rotated plane and vertically stacked
   platforms stay bounded/separate. The directory **retains the complete clipped-triangle array**
   (local positions/normals/UVs and source barycentric mapping) indexed by segment references, so
   lazy patch generation and regeneration after eviction need only the directory (no geometry
   rescan/re-clipping). Translation/rigid rotation reuse directory/roots (scale extracted from the
   matrix is compared with tolerance so rotation rounding does not trigger rebuilds); scale/
   geometry changes rebuild deterministically. A descriptor whose candidates split across patches
   merges its bounds into every patch receiving a segment. Directory metadata, including
   clipped-triangle storage and patch descriptors/segments, is deterministic and budgeted.
2. **Priority lookup**: after sorting a resident patch's roots by priority, retain the compact
   sorted `PriorityLookup` where each entry is `floor(priority * 65535)` (rounded down). Prefix
   binary search returns entries `<= floor(threshold * 65535)`, including the entire threshold
   bucket so no valid candidate is excluded; the vertex shader performs exact rejection. Include
   it in `Bytes`; GPU root records remain authoritative for selection.
3. **Relevant patch generation, interactive painting and activating shared edits**: background
   relevance requests patches whose expanded bounds are within the quality max range/frustum, in
   distance order, skipping patches provably producing zero roots (constant/max endpoint zero, or
   zero endpoint zero with no map/zero coverage across the cell footprint). Patches intersected by
   an **active brush / effective paint stroke** rank ahead of all background patches. Shared edits
   that make previously patch-skipped/uncached grass non-zero (for example constant density
   zero→positive or enabling grass) rank in the same interactive tier for newly non-zero patches in
   distance order. Both use the interactive generation budget
   (`MaxInteractivePatchesBuiltPerFrame`/`MaxInteractiveRootsBuiltPerFrame`) so affected
   resident/visible patches update by the next displayed frame (including paint or activation in a
   previously uncached area). If a stroke or shared activation exceeds the interactive budget, the
   affected visible/resident portion updates next frame and the remaining affected patches complete
   progressively in deterministic brush-distance/distance order ahead of background streaming.
   Background generation/upload uses `MaxPatchesBuiltPerFrame`/`MaxRootsBuiltPerFrame`;
   interactive activation priority is retained until the affected patches are generated or no
   longer desired, and a source disappearing (grass disabled/hidden/unloaded) marks it inactive so
   re-enabling it regains interactive priority. Settings/paint/wind/quality changes do not rebuild
   resident patches; switching PBR/cel updates the resident technique and pipeline selection.
4. **Desired-set admission and budget**: each frame compute the desired resident set before
   allocating: rank relevant patches (interactive brush first, then newly activated shared-edit
   patches, then distance, then stable key),
   greedily select those that fit `GrassZonePatchBudgetBytes` and
   `GrassGlobalPatchBudgetBytes` (counting GPU buffers + priority lookups + directory metadata).
   Admit a new patch only if it is in the desired set (it fits or outranks an existing resident
   patch); evict resident patches not in the desired set. A resident patch is never evicted merely
   because a lower-ranked incoming patch could fit. With a stationary camera/demand exceeding
   budget, after convergence generation and eviction counts are zero until demand changes.
5. **Directory limit, budget blocking and allocation failure**: before allocating a directory,
   estimate metadata bytes from kept triangle/cell counts including the retained
   `ClippedTriangles` array, patch descriptors and segment arrays.
   - `LimitExceeded` (estimate > `GrassDirectoryBudgetBytes = 16 MiB` per placement/submesh) and
     `AllocationFailed` are **permanent** for the current geometry/scale/grass revision: abort
     without partial metadata, keep ground unaffected, report one actionable diagnostic naming
     placement/submesh/limit, and retry only when geometry/scale/grass definition/enabled state,
     placement/zone reactivation or explicit retry changes.
   - `BudgetBlocked (reason, requiredBytes)` is **temporary**: when the directory does not fit
     remaining zone/global budget after evicting non-required patches, record required bytes,
     report one diagnostic and make no per-frame allocation attempt; automatically retry when
     sufficient budget becomes available (another zone unloads, patches are evicted/released, or
     budget changes). A budget-blocked directory must recover without an author edit/reload after
     the competing usage is freed.
   Patch allocation/upload failure releases partial buffers, skips with a diagnostic (one per
   failure event), and retries when relevant again; failures never destructively alter authored
   data.
6. **Lifecycle/release**: hidden or disabled grass draws nothing; removing grass,
   unloading/deactivating a layer, removing a placement, evicting the asset or releasing the zone
   releases the directory and all patches (no detached grass). Re-enabling/reloading rebuilds the
   same deterministic directory/roots, and returning after eviction reloads identical root
   positions. Patch eviction keeps the directory and its retained `ClippedTriangles`, so
   re-admitting an evicted patch regenerates byte-identical roots from directory data without
   rescanning or re-clipping geometry.
7. **Damaged/invalid paint or diagnostic technique**: no grass patch/draw (ground diagnostic
   presentation remains); never interpret damaged data as zero coverage.

## 5. Paint integration

- `PaintRoles.ChannelConsumer` gains
  `GrassSetting of slot : int * setting : string * zero : float32 * full : float32` for every
  `Painted` grass binding on a configured effect (enabled or disabled), for both PBR and cel
  layered definitions.
- A declared channel referenced only by a grass setting is `Used` and offered for painting; its
  label, role, endpoints and consumers appear in `TargetChannel`/`SlotSummary`/Inspector and
  PaintTool warnings using the existing consumer machinery.
- Grass bindings do not alter roles, Blend/Independent stroke math, map layout, dirty uploads,
  undo patches or retention. A fully occupied map can reuse an existing channel; a reference to a
  fifth/undeclared channel is rejected without changing existing assignments.
- `PaintRequirements` emits `(LayeredKey, PaintKey)` pairs for grass-bearing slices, including
  map-less slices with empty paint key (`""`) and neutral/zero shared resources, for both PBR and
  cel. Damaged maps remain `Damaged` and do not create a grass binding requirement.

## 6. Persistence (format 12)

### Layered surface DTO additions

```text
GrassBindingDto =
    | Constant of float32
    | Painted of Channel : PaintChannel * Zero : float32 * Full : float32

GrassColourModeDto = Surface | Tinted | Custom

GrassDto =
    { Enabled : bool
      Density : GrassBindingDto
      Height : GrassBindingDto
      Width : GrassBindingDto
      Curvature : GrassBindingDto
      Variation : GrassBindingDto
      WindResponse : GrassBindingDto
      MaxSlopeDegrees : float32
      ColourMode : GrassColourModeDto
      Tint : Vec3Dto
      Custom : Vec3Dto }

LayeredSurfaceDto.Grass : GrassDto option
```

Decoded values are validated through the same surface/grass validation as editor edits so a
manifest with out-of-range/non-finite/missing-channel data fails with a definition/setting reason.

### Zone staging DTO addition

```text
WindDto =
    { DirectionDegrees : float32
      SpeedMetresPerSecond : float32
      Strength : float32 }

StagingDto.Wind : WindDto option     # absent -> default wind
```

The bundled `project.manifest`, fixtures and `ProjectTests` move to `Version 12`; format 11 is
rejected. `ScenarioZone.captureStaging`, staging equality and `ZoneTemplate` carry `Wind` so
registration, fork, streaming, playback and manifest round-trip preserve it. Paint references,
roles, blobs and existing texture/scalar DTOs are unchanged.

## 7. Runtime state and editor additions

- `GameplayState`: `mutable GrassQuality : Grass.Quality` (default `High`), `mutable WindTime :
  float32` (advanced by `frame.Dt` each update); nothing authored/persisted.
- `Zone`: `mutable Wind : Grass.WindSettings`; `Grass : GrassBatch.GrassBatch` owned alongside
  `Batch`; `Zone.release` releases it; gather delegates to `GrassBatch`.
- `ZoneStaging` / `ZoneContents`: add `Wind`; `empty`/`makeZone` use `Wind.defaultSettings`.
- `Command`: `SetWind of ZoneId * Previous * Next`; apply/undo set `zone.Wind`; `Selection.setWind`
  validates and commits one undoable step (with live preview/commit gesture like the light).
- `EditorState`: wind edit draft/pending values if needed by the Inspector gesture pattern;
  `GrassQuality` lives on `GameplayState` and is edited directly by `MiscPanel`; active paint
  stroke/brush dirty region (target + local-XZ bounds) is exposed to the render sync for
  interactive grass patch priority.
- `GrassBatch`: per-zone spatial-cell patch-directory and bounded resident-patch cache (zone/global
  budget counters including priority lookup, desired-set admission/deterministic eviction,
  background/interactive generation caps, failure diagnostics), retained CPU `PriorityLookup`,
  reusable staging, dirty flags and draw data; steady state gathers allocate nothing and reuse
  buffers; exposes resident bytes/eviction/build counters for the benchmark harness.
- `Benchmark` (runtime): arg-parsed early/final presets, fixed camera traversal, warm-up/timing
  capture, cold first-enable completion to the initial visible eligible patch set, and repeatable
  report; disables the shell's 60 FPS limiter while active.
