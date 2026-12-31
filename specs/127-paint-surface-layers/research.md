# Research — paint surface layers with splat maps

[Plan](plan.md) · [Spec](spec.md) · [Data model](data-model.md) ·
[Authoring](contracts/authoring.md) · [Rendering](contracts/rendering.md) · [Editing](contracts/editing.md)

This research resolves the implementation choices left open by the specification. The governing
constraints are: one placement-owned map per prop/part, four fixed channel identities, proportional
replacement independent of channel order, zero-coverage equivalence with the unlayered base, and
scenario registration that captures paint without coupling registered paint to later local edits.

## D1 — Layered surface expression and format 10

- **Decision**: Extend `Surface.Expression` with
  `Layered of LayeredSurface` where `LayeredSurface` has a required `Base : LayeredBase` and exactly
  four optional fields `Red`, `Green`, `Blue`, `Alpha`. `LayeredBase` is `ImportedBase` or
  `ProjectBase of LayeredTexture`; `LayeredTexture` is `{ Resource : string; TileMetres : float32 }`.
  `PaintChannel` (`Red | Green | Blue | Alpha`) lives in `core/SplatMap.fs` and is used by channel
  helpers and paint math. A layered surface must have 1–4 enabled layers; clearing the last enabled
  layer is invalid and the author switches to the existing unlayered `Imported` or `Texture` surface
  instead. `WindowFade` cannot wrap a layered surface.
- **Rationale**: Four optional fields express the intended authored shape and preserve named channel
  identities for S-syntax, while explicit raw-symbol validation restores the duplicate/unknown/fifth
  channel rejection that the typed record alone cannot enforce. Reusing the existing
  `Layout`/validation style and defining a distinct `StaticLayeredPbr`/`StaticLayeredCel` technique
  pair keeps layered surfaces separate from single texture surfaces while sharing resolver, batching
  and pipeline machinery.
- **DTO/manifest**: Project format bumps 9 → 10. `ExpressionDto` gains `Layered of LayeredSurfaceDto`;
  the DTO uses a fixed `Base` and four optional named channel fields mirroring the authored type.
  Prime's symbolic codec accepts duplicate record fields (last value wins) and silently ignores
  unknown fields, so the malformed input evidence is lost by the time the typed record exists.
  `world/Project.fs` therefore validates the raw `Symbol` structure of a layered surface before
  conversion: duplicate channel names, unknown/extra fields and a fifth channel are rejected with an
  actionable diagnostic. Decode also validates every channel's resource and tile reference.
  Negative manifest tests cover duplicate, unknown and fifth channels. Existing versions are
  rejected as before; the bundled `project.manifest` is updated to version 10.
- **Alternatives rejected**: a list of `(channel, texture)` entries would allow duplicate/unknown
  channels and shift semantics if empty slots were skipped; encoding layer identity in technique
  variants would proliferate pipelines. Nested layered surfaces, per-channel lighting and
  shader-to-shader references remain deferred by the spec.

## D2 — Splat map representation, quantization and weight math

- **Decision**: `core/SplatMap.fs` defines an immutable reference-equality `Map` holding:
  `OriginX`, `OriginZ` (local X/Z minimum), `ExtentX`, `ExtentZ` (local positive extents),
  `Width`, `Height` (positive sample dimensions), and `Weights : byte[]` (`Width * Height * 4` RGBA8
  bytes in Red, Green, Blue, Alpha order). Each weight is `0..255`; the four weights at a sample sum
  to at most `255`. The base supplies the remaining fraction for the slot's enabled weights. The map
  is a reference-equality value because its array is large and immutable; runtime change detection
  and command/undo checks compare map references, not bytes. Scenario staging/fork comparisons use
  a **semantic paint equality** helper instead (mapping metadata plus payload identity: reference
  fast path, then hash/byte equality), so a map restored by undo with identical pixels but a new
  reference does not restage an otherwise unchanged capture and preserves existing staging
  identities. Maps are copied once per stroke into a mutable draft buffer and frozen into a new
  `Map` on commit; committed maps are never mutated.
- **Rationale**: RGBA8 matches the GPU splat texture and keeps payload size bounded (`640 × 320` is
  about 0.8 MB instead of many megabytes of floats). Byte precision stays within the spec's
  one-percentage-point acceptance bounds (50% → 128/255 ≈ 50.2%, then 75.3%, 87.8% for repeated 50%
  strokes) when the full replacement is computed before rounding; RGBA8 still has a ~1/255
  quantization limit, so very weak strokes may be no-ops. Reference equality avoids expensive deep
  array comparisons in runtime settings/undo; semantic equality is limited to scenario staging/fork
  comparisons where pixel-identical restored maps must preserve identities.
- **Replacement formula (FR-006)**: compute the complete replacement in floating point from the
  previous normalized weights before quantizing, never rounding retained and added coverage
  separately. For effective strength `s ∈ [0,1]`, paint computes `retained_j = prev_j * (1 − s)` for
  all four channels and `result_selected = retained_selected + s` (others remain `retained_j`); erase
  computes `result_selected = prev_selected * (1 − s)` with the other three unchanged. Quantize the
  resulting channel weights together (round to nearest `0..255`) preserving the `sum ≤ 255`
  invariant, reducing channels deterministically if independent rounding would exceed it. The base
  share is `(255 − sum(enabled weights)) / 255`; disabled channels contribute no weight. Painting one
  channel therefore scales the other stored weights, including dormant channels and channels the
  chosen slot disables, and can indirectly reduce another enabled channel in a slot that shares the
  map — the exact semantics required by the clarified FR-006/FR-007. Tests cover weak strokes near
  quantization limits and monotonicity (a non-decreasing effective strength must never reduce the
  resulting selected coverage).
- **Channel order independence**: the formula is symmetric in the four stored weights; an enabled
  channel mapping only changes which stored weight is selected. Tests assert equal shares in either
  order within one percentage point.
- **Payload**: raw bytes are `Width * Height * 4`; the reference hash is SHA-256 over those bytes
  (lowercase hex). A payload with a wrong length, unreadable file or hash mismatch is damaged. The
  metadata (origin/extent/dimensions) is persisted in the manifest and validated on load; structural
  metadata errors are reported on the target and retain the reference as `Damaged`.

## D3 — Initial footprint, resolution and physical units

- **Decision**: A target's local XZ bounds are its `EnvironmentRender.Bounds` (mesh-local bounds of
  the whole prop or the part's submesh range). The map origin is `(Bounds.Min.X, Bounds.Min.Z)` and
  extent is `(Max.X − Min.X, Max.Z − Min.Z)`, both in mesh-local space. Physical width/depth apply
  the target's local axis scales from its effective world transform
  (`Entity.modelMatrix` with orientation/layer placement): `scaleX = length(transform(local X))`,
  `scaleZ = length(transform(local Z))`, independent of rotation and translation. Raw dimensions
  are `ceil(physicalWidth * density)` and `ceil(physicalDepth * density)` with a minimum of 1 sample
  per axis and default density 32 samples/metre. If the longer axis exceeds 4096 samples, density is
  reduced by `4096 / longestRaw`, both axes are recomputed proportionally and the editor shows the
  resulting dimensions and reduction before painting. Zero or non-finite X/Z extent fails with an
  actionable diagnostic and leaves the scene unchanged.
- **Rationale**: This directly implements FR-008/FR-009 and the clarified local-axis rule: a rotated
  20 × 10 m field still yields 640 × 320, while a non-uniformly scaled target applies both axis
  scales. Storing the map in mesh-local coordinates makes transforms carry paint with the mesh.
- **Alternatives rejected**: world-axis AABB extents would change with rotation and violate the
  clarified rule; deriving resolution from the paint map's pixel count or world bounds after first
  paint would break the stored mapping/resolution guarantee.

## D4 — Target ownership and the live/scenario split

- **Decision**: A standalone prop stores `Paint : SplatMap.Paint option` in `PropState` (where
  `Paint = Painted of Map | Damaged of Reference * string`). Environment parts store paint in their
  owning layer's `LayerSettings.PartPaints : SplatMap.PartPaint array`, keyed by the same
  `(Name, SubmeshIndex, SubmeshCount)` tuple used by `PartSurfaces`; entries are retained alongside
  `PartSurfaces` across linked-layer materialisation and layer reloads. A part's paint entry is
  painted and merged on rename and removed on explicit unique-part deletion (ambiguous twin deletion
  keeps the shared key, matching surface rules). Standalone prop duplicate copies the immutable
  `PropState.Paint` reference; later edits create new maps so copies diverge. Painting is allowed on
  linked and editable layers because it edits paint coverage, not geometry; it is not gated by the
  geometry part-edit permission. For this first implementation, an ambiguous environment-part target
  (two parts with the same name and submesh range) is refused with an actionable diagnostic rather
  than sharing a map: `PaintTarget` resolution requires a unique part key. This avoids expanding the
  feature into an environment placement-identity refactor.
- **Rationale**: `PropState` is already the authored/captured value for standalone props and is
  carried by prop commands and scenarios. Linked layers deliberately do not capture their generated
  parts, so a layer-keyed part-paint array is required to survive asset reload and scenario staging.
  Keeping paint maps immutable and separate from scenario registry values makes local strokes and
  registration snapshots independent by construction. Refusing ambiguous part targets keeps one
  map per unique placement without a broader identity redesign.
- **Alternatives rejected**: storing part paint only on the live `Prop` state would lose it when a
  linked layer unloads/reloads or when a scenario is forked; storing paint inside `PartSurfaces`
  would conflate shader assignments with coverage and make the existing surface editor handle large
  payloads; storing paint in a global target-id table would make scenario capture/undo and duplicate
  ownership much harder; assigning a new stable identity to every environment part is deferred as an
  environment model refactor.

## D5 — Persistence: content-addressed paint blobs and manifest references

- **Decision**: Persisted scenarios store metadata-only `PaintRefDto` values:
  `{ Hash, OriginX, OriginZ, ExtentX, ExtentZ, Width, Height }` on prop state and layer part-paint
  entries. Payloads are written atomically as `paint/<hash>.splat` beside `project.manifest`, where
  `<hash>` is lowercase SHA-256 of the raw RGBA8 bytes. Loading reads the manifest, validates the
  reference metadata and attempts to read/hash/validate each payload; success yields
  `Painted map`, any missing/unreadable/size-mismatch/hash-mismatch/invalid-metadata case yields
  `Damaged (ref, reason)`, retained in the scenario and reported with target/reason. External-reload
  validation rejects a candidate containing damaged paint; startup/open accepts and retains damaged
  references with diagnostics. Before a registration commits, its captured maps' missing payloads are
  written atomically; a payload write failure refuses registration and leaves the previous manifest,
  all previously referenced payloads, history and live state unchanged. Individual atomic writes do
  not make a multi-map registration atomic across files: blobs already written by the failed attempt
  may remain on disk as unreferenced content-addressed files (permitted; the manifest does not
  reference them). Manifest writes only metadata; if the manifest write fails, the previous manifest
  and all previously referenced blobs remain readable. Blobs are never deleted on
  undo/redo/registration replacement, so earlier registered versions remain recoverable.
- **Rationale**: A 4096² map is 64 MB raw; embedding base64 in S-syntax would make the manifest
  enormous and rewrite it on every unrelated shared-library edit. Content addressing deduplicates
  identical maps, detects corruption, makes rename/duplicate independent of filenames and gives
  atomic old/new manifest behavior for free. Blob paths are validated as a fixed `paint/` directory
  under the project root and never touch `assets/`, source models or project texture images.
- **Alternatives rejected**: base64 in `project.manifest` is simple but unbounded and fragile for
  large maps; per-target mutable files would need rename/duplicate/cleanup protocols and make a
  failed registration capable of corrupting a prior version; storing only live memory would lose
  registered paint on reopen.

## D6 — Scenario registration and undo separation

- **Decision**: No new scenario command type is needed. `ScenarioContents`/`ScenarioZone.Staging`
  already captures `PropState` and `LayerSettings`, so paint values are captured automatically.
  Live paint strokes use zone-level `PropPaintSet`/`PartPaintSet` commands and never mutate the
  scenario registry. Registration uses the existing state-level `SetScenario` command, whose
  before/after registry snapshots contain immutable map references; undo/redo of registration
  replaces only `GameplayState.Scenarios` and leaves live zones untouched, while undo/redo of paint
  commands changes only live targets. Registration validation rejects live/scenario damaged paint
  and pre-writes payload blobs before committing. Scenario clear/delete undo/redo restores or removes
  registration metadata, with blobs retained.
- **Rationale**: This directly satisfies the clarified FR-015 semantics and mirrors the existing
  `ScenarioPanel`/`SetScenario` model. Because `Map` is immutable/reference-equal, before/after
  registry snapshots are cheap references and cannot be changed by later strokes.
- **Alternatives rejected**: making paint a side table outside scenario contents would require a
  parallel capture/undo protocol and could desynchronise registered ownership; scanning the live
  scene to undo a registration would break the "undo registration changes only the registered
  scenario" rule.

## D7 — Brush structure, falloff and stroke accumulation

- **Decision**: Brush settings are held transiently in `EditorState`: `PaintMode`, `Radius` (world
  metres, positive, default 1), `Strength` (0–1), `Hardness` (0–1), `Channel`, `Erase`, and a
  per-target pre-creation density draft (default 32 samples/m). A stroke captures these settings at
  start; changes mid-stroke update the preview/next stroke but not the active stroke. The brush metric
  uses the target's complete transformed local-XZ basis: for a local displacement `(dx, dz)`, map it
  with the full effective world transform's local X and Z axes (`w = dx·axisX + dz·axisZ`) and
  measure distance in world space (horizontal ground assumption) against `Radius`. This handles
  ordinary rotation, non-uniform scale, and non-orthogonal transformed axes from a rotated part
  inside a non-uniformly scaled layer; do not divide by independent axis lengths. For a sample at
  normalized distance `t = worldDistance / Radius` (centre 0, outer footprint 1), falloff is:
  `t ≤ hardness → 1`; `t ≥ 1 → 0`; otherwise `q = (t − hardness)/(1 − hardness)` and
  `falloff = 1 − q²(3 − 2q)` (smoothstep). Influence is `Strength * falloff`; zero strength is a
  no-op. Full hardness (`hardness = 1`) is a hard edge out to `t = 1`.
- **Segment sampling and frame-rate independence**: Each drag frame processes the local-XZ segment
  from the previous valid hit to the current valid hit. Transform the segment endpoints and sample
  points through the complete local-XZ-to-world basis into world space, then compute the exact
  minimum distance from the sample to the segment there; this is the continuous union of the brush
  along the path and is independent of how many display frames subdivide the same path (and avoids
  the non-orthogonal-axis distortion of per-axis radius division). Maintain a per-stroke `float32[]`
  maximum influence per sample; new influence only raises the maximum. At each increased sample,
  recompute its four weights from the **stroke-start** weights using `SplatMap` replacement (or
  erase) with the maximum influence so holding still or retracing never compounds. On the first
  effective hit for an unpainted target, create the blank map using the planned extent/resolution;
  if the stroke is cancelled before any effective change, discard it and leave no map. Releasing the
  mouse commits any accumulated effective change regardless of the final cursor position; a miss
  only clears the interpolation anchor until the cursor returns.
- **Hit clipping**: Hits are computed by transforming the screen ray into target mesh-local space and
  intersecting the target's loaded submesh triangles (positions/indices retained for physics), only
  when the selected target is eligible and resident. Occlusion is tested at the **brush centre
  only**: the selected target is valid at the cursor when it is the nearest visible opaque surface
  under the ray; the hit distance is compared against other visible opaque environment parts and
  props so paint cannot pass through intervening geometry at the cursor (a building, vehicle or
  neighbouring part). A hidden target, an occluded centre hit or a miss clears the last valid hit,
  so a re-entry begins a new segment and never bridges empty space or paints through the occluder at
  the cursor. Occlusion is evaluated only at sampled cursor positions, not at interpolated brush
  centres along a drag segment: a fast stroke that jumps across a thin occluder between two valid
  sampled hits may paint underneath it; this is an accepted limitation for this version and
  frame-rate equivalence compares equivalent sampled paths. The brush footprint is not individually
  visibility-tested and may extend beneath neighbouring geometry on the selected target; full
  footprint occlusion is out of scope for this implementation. Samples outside the target's local
  XZ bounds are clipped by the map grid. A zero-width/depth target reports why painting is
  refused.
- **Stroke cancellation and GPU rollback**: Dirty-region draft uploads change the GPU paint texture
  during a stroke. Cancellation and failed-stroke rollback restore the exact pre-stroke map and also
  restore the GPU texture from the stroke-start map (or invalidate the entry and force a full upload)
  before the next displayed frame, even when the committed map reference matches the last uploaded
  reference.
- **Active-stroke interaction policy**: while a paint stroke is active, undo/redo and scenario
  registration (editor and MCP) are refused; external polling is suspended for the whole stroke and
  resumes against the latest file after completion/cancellation (not merely deferred at final
  acceptance); selection or mode change cancels the stroke. General rule: an active paint
  draft must never enter another command's captured state — any operation that could capture,
  replace or invalidate the target or its owning layer/settings (delete/duplicate, layer or
  scenario reset/fork, MCP `setLayerSettings`, collision/material edits) cancels the active stroke
  before executing. The guard applies consistently to editor actions and MCP request handlers
  (including MCP requests processed before the editor update in `Shell.fs`), so a partial draft can
  never be captured or later restored by an unrelated history command. Gizmo drags follow the
  existing equivalent protection.
- **Rationale**: Exact segment-distance sampling gives frame-rate-independent coverage without
  adaptive stamping heuristics; tracking max influence per sample directly implements FR-012 and the
  clarified "once per stroke" rule. The smoothstep falloff gives a full-strength core of radius
  `hardness × radius` and a soft edge that reaches zero at the outer footprint.
- **Alternatives rejected**: stamping at a fixed angular/linear step is frame-rate dependent and can
  leave gaps; compounding per frame violates FR-012; using a world-space AABB or physics box hit
  misses holes/concavity and cannot produce exact local hit points.

## D8 — Undo payloads and exact restoration

- **Decision**: Add `SplatMap.PaintChange`:
  - `PaintSet of Before : Paint option * After : Paint option` — full map payloads for map creation,
    Reset Paint and damaged-reference removal; both sides are references/values immutable.
  - `PaintPatch of Layout : MapLayout * Changes : SampleChange array` — sparse per-sample
    `(Index, BeforeRGBA : uint32, AfterRGBA : uint32)` for ordinary strokes on an existing map.
  `Command` gains `PropPaintSet (ZoneId, Ref, Change)` and
  `PartPaintSet (ZoneId, LayerId, Name, SubmeshIndex, SubmeshCount, Change)`; both are zone-level
  commands with `placeOf`/`apply`/`undo` and one step on the unified history. `Zone` applies the
  change to the target's paint storage and refreshes the target slice/batch as needed. Undo/redo
  verifies the current map layout matches a patch and fails loudly on a broken history invariant.
  `Reset Paint` uses `PaintSet` to remove a painted/damaged map; undo restores the previous map
  (including `Damaged` metadata), redo removes it. A first stroke that created a map is `PaintSet`
  with `Before = None`; undo removes the map, redo restores the whole map.
- **Rationale**: Patch payloads keep per-stroke history bounded by the brush footprint rather than
  the whole map, which matters at the 4096-sample cap while preserving byte-exact prior/resulting
  coverage. Using full maps only for creation/removal keeps first-stroke and Reset semantics simple.
  `PartPaintSet` avoids serialising the whole `LayerSettings` twice per stroke.
- **Alternatives rejected**: full before/after map copies per stroke are memory-prohibitive for large
  maps; storing only influence and replaying is not byte-exact after quantization and would make
  resize/history interactions fragile.

## D9 — Zero-coverage resolution and layering eligibility

- **Decision**: A painted target with a layered definition resolves to `StaticLayeredPbr` or
  `StaticLayeredCel` only while the target has a `Painted` map and the effective definition is
  layered. With no map, a layered definition resolves to the equivalent unlayered **base** technique:
  Imported base → `StaticPbr`/`StaticCel`; project-texture base → `StaticTexturePbr`/`StaticTextureCel`
  with the base resource and tile metres. This makes unpainted targets byte-for-byte identical to the
  corresponding unlayered surface under both lighting choices. A `Damaged` map resolves to
  `StaticDiagnostic` and reports target/reason; painting is refused until repaired or reset.
  Layered surfaces use the same opaque static eligibility rule as texture surfaces: reject actors,
  window fades, cutout/masked and blended static submeshes; validate effective inheritors and slot
  overrides through the existing resolver chain. Definition edits/assignments keep existing
  shared/local validation and registration rules.
- **Rationale**: Resolving to existing base techniques avoids needing a splat texture for unpainted
  surfaces and guarantees FR-005 exactness; switching technique on first map creation/reset/undo is
  a cold resolve and is marked dirty in the batch. Treating damaged paint as diagnostic makes the
  "distinguishable from unpainted" requirement visible.
- **Alternatives rejected**: always rendering the layered shader with zero weights would require an
  extra zero splat texture or uniform path and risks subtle lighting differences at zero coverage;
  rendering damaged paint as the base would make damage indistinguishable from intentional unpainted.

## D10 — Rendering path, sampler budget and blending semantics

- **Decision**:
  - Add `StaticLayeredPbr`/`StaticLayeredCel` techniques and opaque static pipelines (three cull
    variants each) using new shaders `layered.vert`, `layered-pbr.frag`, `layered-cel.frag` and
    `common/layered-material.glsl`. Layered surfaces are opaque only; no blend/window layered pipeline
    exists. The existing `textureInstanceLayout` (one extra vec4) carries map origin/extent in `Data0`.
  - `ResolvedEntry` gains `LayeredKey` (effective definition name, empty for non-layered) and
    `PaintKey` (opaque target key, empty when no map); `EnvironmentBatch` draw-group keys include both
    so different definitions/maps bind independently. Per-instance `Data0 = (OriginX, OriginZ,
    ExtentX, ExtentZ)` for layered entries; single-texture entries keep `Data0.X = TileMetres`.
  - `PaintStore` owns GPU splat textures keyed by `PaintKey` (RGBA8 linear, clamp sampler, no mips)
    and builds a layered binding view from `ShaderLibrary` + `ProjectTextures.BindingView`. Dirty
    region uploads update only changed sample rectangles; full upload occurs on map creation/load.
    A missing/damaged/unavailable binding falls back to `StaticDiagnostic`.
  - SDL GPU limits a shader stage to 16 samplers (fixed-size Vulkan binding arrays), so four
    separate layer sampler sets (26 PBR samplers) are impossible. Bind each layer map role as a
    four-slice `TextureType2DArray` (slice order Red, Green, Blue, Alpha) alongside the base
    material's 2D slots and the splat map: PBR = 5 base + 5 layer arrays + 1 splat = 11 samplers;
    cel = 3 base + 3 layer arrays + 1 splat = 7 samplers. Imported base PBR maps to glTF bindings:
    albedo/normal/emissive from material, roughness slot holds the glTF metallic-roughness texture
    (sampled `.g`/`.b`), metallic slot is placeholder; imported cel uses albedo only to match the
    existing static cel surface. Project base uses the existing `ProjectTextures` order and
    semantics (albedo, normal, emissive, roughness `.r`, metallic `.r`; omitted maps use white
    placeholder + flags). `SurfaceBinding` reuses one 11-element binding array and one uniform
    staging buffer; no per-frame array allocation.
  - Layer arrays are prepared from the retained `ProjectTextures` source pixels (no file reads):
    choose common dimensions = maximum width/height across the enabled channel resources supplying
    that role (1×1 placeholder array when none do), resample present sources deterministically to
    those dimensions, then select the GPU format **once for the whole array** from every resampled
    contributing image rather than per image (same-sized normal maps can individually select BC5 or
    RGBA8, and an array requires one format), using the existing format matrix: albedo/emissive use
    BC7 sRGB when every contributor is eligible, otherwise RGBA8 sRGB for every slice; roughness/
    metallic use BC7 linear when every contributor is eligible, otherwise RGBA8 linear; normals use
    BC5 linear only when every contributor is BC5-eligible, otherwise RGBA8 linear. Never swap sRGB
    and linear interpretations for a role. Disabled, omitted and neutral placeholder slices are
    prepared in the selected format. Only the four **layer** normal decode modes derive from the
    layer array format; the **base material's** normal decode mode stays independent and derives
    from the base 2D texture's own format/convention (a BC5 base is not forced to RGBA8 decoding by
    an RGBA8 layer array, nor the reverse). Create a `LayerCount = 4` 2D array and upload each slice/mip via a
    new array copy helper. Arrays are cached by ordered source resources, role, dimensions and
    selected format — not by definition name, tile size or lighting — so identical layer images are
    shared across definitions and unrelated shader/tile edits do not rebuild them. This matters
    because arrays duplicate resampled pixels: a fully populated four-layer PBR definition adds
    roughly 27 MiB at 1024², 107 MiB at 2048² and 427 MiB at 4096² including mips (BC7/BC5 roles).
    A missing/unreadable source makes the layered binding unavailable and draws `StaticDiagnostic`.
    Base project textures remain the existing single 2D bindings.
  - Array creation is fallible (memory exhaustion, unsupported dimensions, compression or
    transfer/upload failure), so edits that change layer arrays (shared-definition/texture edits,
    undo/redo and accepted external reloads) are transactional: prepare all affected replacement
    arrays before accepting the edit, keep existing working bindings live until all replacements
    succeed, and on failure roll back to the previous arrays/bindings, keep existing materials
    renderable and report an actionable diagnostic. Arrays are released when no longer referenced
    and at shutdown.
  - Uniform: a layered block named `mat` with imported base factors/flags, base/project flags and
    tile, four per-channel mode flags, four layer tile values, light/camera fields shared with
    `pbr.glsl`/`cel.glsl`. Shader computes splat weights (inside `[0,1]` else zero), ignores disabled
    channels, derives `baseWeight = max(0, 1 − sum(enabled weights))`, and blends material properties
    linearly: albedo, emissive, roughness, metallic; world-space normals are decoded per source
    (imported base using original UVs and the exact `static-material.glsl` tangent-frame convention;
    project sources using metric UVs and the signed-determinant convention), weighted, summed and
    normalised. Cel ignores roughness/metallic; base imported cel keeps existing static-cel
    conventions (albedo/geometric normal/no emission) while project base and layers contribute
    albedo/normal/emission so zero coverage matches. PBR reuses `common/pbr.glsl`; cel reuses
    `common/cel.glsl`. Output is opaque (no texture image alpha or paint Alpha weight changes opacity).
  - Paint map UVs use mesh-local `aPosition.xz`; project texture UVs use the existing metric local-XZ
    mapping (`vMetric / tile`), so scaling changes repeat counts while paint follows local features.
    Imported base uses original `aUV`.
- **Rationale**: This reuses existing shader conventions and lighting helpers, guarantees the exact
  zero-coverage identity through base technique resolution (including imported normal mapping), and
  keeps draw-path allocations out of the per-frame path. Texture arrays keep the four-channel
  authoring model and existing project texture resources while fitting the 16-sampler SDL limit;
  resampling/format harmonisation is a contained, documented cost per layered definition. Imported
  normal sampling preserves `static-material.glsl`'s tangent frame so painting a small patch cannot
  change normal mapping elsewhere on the imported surface.
- **Alternatives rejected**: four separate per-layer sampler sets need 26 PBR samplers and exceed
  SDL's 16 limit; arbitrary atlas packing would duplicate the same resampling/format decisions with
  worse indexing and content addressing; a separate render pass would disturb ordering/lighting;
  per-resource shader variants are unnecessary because definition + texture bindings are looked up
  per draw group. Pre-allocating arrays for every unused definition at startup is rejected as
  unnecessary work; arrays are built lazily per definition when a binding is needed.

## D11 — Validation, diagnostics and recovery

- **Decision**: Structural validation rejects invalid layered definitions (missing/empty layers,
  unknown/missing resources, invalid tile sizes, invalid channel input, window wrapping, actor
  eligibility), invalid target assignments, invalid paint metadata/part-paint keys and malformed
  payloads. Runtime diagnostics identify target, scenario/zone/layer/part/prop and reason for:
  missing/damaged paint, damaged/missing project texture bindings used by a layered definition,
  zero-width/depth targets, ineligible targets, blocked painting on damaged paint and refused
  registration. Damaged paint is retained in `PropState.Paint`/`LayerSettings.PartPaints` as
  Damaged (ref, reason)`, renders diagnostically, blocks registration of affected live/contents, and
  is recoverable by restoring the missing payload through an explicit **Retry Load** action (re-read
  and validate the referenced payload on demand, restore appearance, clear the diagnostic and
  preserve current history/unregistered work; no filesystem watcher) or Reset Paint. Reset Paint is
  available from the Inspector whenever stored paint exists (healthy or damaged), independent of
  current shader layering or paint-mode availability; it is one undo step and can discard damaged
  references. Retry Load is offered **only** for `Damaged` references (a healthy map may be
  unregistered/in-memory with no payload reference to re-read); unpainted targets offer neither
  action. Environment layer paint lives in `LayerSettings.PartPaints`, so unresolved stored entries
  (orphaned by layer reload/re-export, or ambiguous twins) are listed in the environment layer
  Inspector by stored identity with the same availability rules (Retry Load only when damaged,
  Reset Paint whenever paint exists) even without a selectable live part; painting still requires
  a unique live visible target.
- **Rationale**: Matches FR-016/FR-017 and the clarified recovery path; keeping diagnostics structured
  at the target allows the Inspector to explain and recover without rewriting authored references.
- **Alternatives rejected**: silently dropping damaged maps on open would violate "distinguishable
  from intentionally unpainted" and lose evidence; blocking the whole project would make one damaged
  map prevent unrelated editing.

## Testing strategy

- Pure/headless tests cover map layout/rotation/scale/density cap, weight quantization and channel
  order, float replacement before quantization, weak strokes/monotonicity, falloff/hardness, exact
  segment influence, max-per-stroke accumulation, patch undo/redo, semantic paint equality and
  scenario fork staging identity preservation, payload hashing/corruption, format 10 round-trip,
  layered validation/rewrite/usage, target keys and ownership lifecycle (rename/delete/duplicate/
  linked reload), ambiguous-part refusal, scenario capture and registration undo separation, Reset
  Paint and Retry Load, damaged-paint refusal/recovery and external reload rejection.
- GPU-bound tests (stand-in bindings where needed) cover paint texture creation/dirty region upload,
  layer-array preparation (dimensions/resampling, role-matrix sRGB/linear selection, mixed-format
  normal maps forcing one shared array format, base-vs-layer normal decoding mismatches in both
  directions, slice order, source-set cache/release, memory behaviour), transactional array
  rebuild rollback on failure, layered binding/uniform/sampler layout (11/7), zero-coverage base and
  imported-normal visual equivalence (including mirrored UVs before/after first stroke and after
  erasing everything), cancelled-stroke GPU texture restoration, draw-group keys, diagnostic
  fallback and release ordering. Shader binary checks compile the layered GLSL and compare SPIR-V.
- Editor tests drive the paint tool headlessly where possible: target/channel selection, settings
  locked at stroke start, miss/occluded-hit/re-entry no-line, cancel on escape/selection/mode
  change, active-stroke protection (undo/redo refused, editor/MCP registration refused, external
  external polling suspended and resumed against latest file, any capture/replace/invalidate operation cancels first so the draft never enters
  another command), density display, Reset Paint/Retry Load
  availability on unlayered/damaged targets and unresolved stored environment part entries, and
  one-step history behaviour.
- End-to-end acceptance follows [quickstart.md](quickstart.md) for SC-001–SC-008.
