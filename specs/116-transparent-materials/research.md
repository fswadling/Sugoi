# Research: Alpha transparency for static materials

**Feature**: `116-transparent-materials` | **Date**: 2026-12-27

## D1 — Opacity model and glTF parsing

- **Decision**: Add `Gltf.AlphaMode = Opaque | Mask | Blend` and two fields to
  `Gltf.Material`: `AlphaMode : AlphaMode` and `AlphaCutoff : float32`. Parse `alphaMode`
  from the material JSON with `OPAQUE` (default when absent), `MASK` and `BLEND`
  accepted; any other string raises a `gltf:` error naming the source path, material index,
  material name and offending value. Parse `alphaCutoff` with default `0.5f`. Keep
  `BaseColor.W` (the base-colour alpha) and all texture references unchanged.
  `doubleSided` is not parsed: the static pipeline already uses `CullMode.None` and
  renders both faces for every environment/prop material.
- **Rationale**: The existing parser carries base-colour alpha but never interprets it;
  the three glTF modes map directly to the three required runtime behaviours (opaque,
  cutout, blend). Rejecting unknown modes satisfies FR-011 and Constitution II rather
  than silently treating malformed data as opaque. All Midori School materials declare
  `doubleSided: true`, and the current renderer already renders both faces, so parsing
  that flag would add a code path with no behavioural change.
- **Alternatives considered**:
  - Parse only a Boolean "transparent" flag: loses the cutout/blend distinction and the
    cutoff value required by FR-004.
  - Treat unknown `alphaMode` as `OPAQUE`: hides malformed assets and violates FR-011.
  - Case-insensitive matching: glTF mode strings are upper-case specified values;
    accepting variants silently would mask malformed declarations (§FR-011).
  - Parse `doubleSided` and switch cull mode per material: no asset needs it and it
    would add pipeline variants and batching constraints for no visible gain.

## D2 — Effective-opacity classification and texture alpha summary

- **Decision**: Add `TextureCompression.AlphaClass = AlphaOpaque | AlphaBinary | AlphaPartial`
  and compute it once per prepared texture from the decoded RGBA pixels in
  `TextureCompression.preparePixels`:
  - `AlphaOpaque`: every texel's alpha byte is `255`;
  - `AlphaPartial`: at least one texel has alpha in `1..254`;
  - `AlphaBinary`: every texel is `0` or `255` and at least one is `0`.
  Store it on `PreparedTexture` as `Alpha : AlphaClass`, persist it in the `.texcache`
  header, and expose a pure classifier:
  ```fsharp
  /// Runtime opacity of a glTF material given its albedo texture's alpha summary.
  val effectiveAlphaMode : Gltf.Material -> AlphaClass option -> Gltf.AlphaMode
  ```
  in `render/Texture.fs` (which already opens `TextureCompression` and is compiled after
  `Gltf`). Rules, with `factorAlpha = clamp 0.0f 1.0f BaseColor.W` and effective alpha
  `factorAlpha * albedoAlpha` (or `factorAlpha` without an albedo texture):
  - declared `Opaque` → `Opaque`;
  - declared `Mask` → `Mask`;
  - declared `Blend`:
    - `factorAlpha < 1.0f` → `Blend`;
    - `factorAlpha = 1.0f` (authored `>= 1.0f` saturates) and no albedo texture or
      `AlphaOpaque` → `Opaque`;
    - `factorAlpha = 1.0f` and `AlphaBinary` → `Mask` (the FR-004 cutout exception);
    - `factorAlpha = 1.0f` and `AlphaPartial` → `Blend`.
  `Assets.resolveMaterial` resolves the albedo texture's prepared alpha class and writes
  the effective mode + `m.AlphaCutoff` into `Texture.Material`.
- **Rationale**: Midori School marks 19 materials `BLEND`, but many are fully opaque
  walls/floors/window frames whose albedo alpha is exactly 255; treating them as blended
  would remove their depth writes and let glass bleed through them. Texture-content
  classification is the smallest automatic rule that satisfies the clarified exact-alpha
  and binary-cutout rules. Scanning alpha bytes is one linear pass over the already
  decoded RGBA image (the same data compression consumes); cold prepare cost is small
  relative to decode/BC7 work, and cache hits avoid the scan entirely.
- **Alternatives considered**:
  - Treat every `BLEND` as blended: breaks opaque walls (depth), adds overdraw and
    sorting cost, and fails SC-003.
  - Inspect only `BaseColor.W` and whether a texture exists: misclassifies all textured
    walls as blended and misses texture-only glass/cutouts.
  - Re-decode textures on cache hits to inspect alpha: defeats the derived cache.
  - Sample sparse pixels: can miss small transparent cutouts and is non-deterministic
    with respect to image layout; exact scan is cheap enough.
  - Author per-material overrides in manifests: asset-authoring workflow change outside
    the requested automatic feature and spec assumptions.

## D3 — Cache header v3 for the alpha summary

- **Decision**: Bump `TextureCompression.cacheFormatVersion` from `2u` to `3u`, keep
  `CodecVersion` unchanged, and use header byte 10 for `alphaClass` (`0 = AlphaOpaque`,
  `1 = AlphaBinary`, `2 = AlphaPartial`); byte 11 stays reserved and must be zero.
  `parseCacheHeader` validates the version, alpha code and reserved byte; `tryReadCache`
  restores `PreparedTexture.Alpha`; `storeCache` writes version 3 and the alpha code.
  All other header fields, key material (path/revision/interpretation plus
  `CodecVersion`) and file naming are unchanged.
- **Rationale**: The existing v2 header has reserved bytes; a v2 entry has no trustworthy
  alpha summary, so it must miss and regenerate once (spec assumption). With the same key
  the existing atomic-write path overwrites the file after the miss; cleanup treats v2
  entries as malformed/unattributable stale entries using existing rules. The encoder
  itself does not change, so `CodecVersion` stays as-is.
- **Alternatives considered**:
  - Leave the cache format unchanged and rescan on every load: impossible for compressed
    cache hits without decoding blocks, and would change cold/warm loading behaviour.
  - Bump `CodecVersion` as well: invalidates keys too; unnecessary because the header
    version already rejects old files and the encoder is unchanged.
  - Put `AlphaClass` in the filename: duplicates key logic and breaks cleanup attribution.
  - Add a separate sidecar file: adds I/O and cleanup surface outside the existing cache
    contract.

## D4 — Static blend pipeline and shader contract

- **Decision**: Refactor the static pipeline creation in `render/Gpu.fs` into a private
  builder shared by the existing opaque pipeline and a new `StaticBlendPipeline`:
  - same `static.vert.spv` / `static.frag.spv`, vertex layout and MSAA state;
  - rasterizer remains `CullMode.None`, `FrontFace.CounterClockwise`;
  - depth test enabled (`LessOrEqual`), **depth write disabled**;
  - colour target blend enabled with `SrcAlpha` / `OneMinusSrcAlpha` / `Add` for colour
    and alpha (same factors as `render/Ui.fs`);
  - added to `Gpu.Gpu`, created in `Gpu.create`, released in `Gpu.destroy`.
  `StaticMesh.drawInstanced` keeps the 128-byte `MaterialUniform` block unchanged and packs
  the new fields into the two unused components of `uFactors`:
  - `uFactors.z = material.AlphaCutoff`;
  - `uFactors.w = alpha mode code` (`0 = Opaque`, `1 = Mask`, `2 = Blend`).
  `shaders/static.frag` samples the albedo texture as a `vec4` (or `vec4(1.0)` when
  `uFlags.x` is false), computes `alpha = texel.a * uBaseColor.a`, discards when
  `mode == 1 && alpha < cutoff`, and writes final output alpha as `alpha` for mode 2 and
  `1.0` for modes 0/1. Existing diffuse/specular/normal/emissive/gamma logic is
  unchanged. Rebuild `shaders/static.frag.spv` with
  `glslc shaders/static.frag -o shaders/static.frag.spv`.
- **Rationale**: One vertex/fragment shader and one uniform layout serve all three modes;
  only pipeline state differs, which keeps the existing per-material push and instancing
  path intact. The depth-write-off blended pipeline is the standard ordered transparency
  approach; opaque and cutout materials keep depth writes, preserving FR-002/FR-004/FR-009.
  Packing cutoff/mode into existing unused `uFactors` components avoids growing the
  uniform or touching every existing field.
- **Alternatives considered**:
  - A separate fragment shader for transparency: duplicates PBR code and doubles shader
    build/load work.
  - Grow `MaterialUniform` to 144 bytes with a new `uAlpha` vec4: clearer names but
    touches the uniform size/push contract and adds padding for no functional benefit;
    packing is documented in the contract instead.
  - Depth writes on for blended surfaces: causes later transparent fragments to fail
    depth against earlier ones and breaks back-to-front compositing.
  - Back-face culling for glass: single-sided panes would disappear from one side and
    existing double-sided assets would change.
  - Alpha-to-coverage: changes edge appearance beyond the MSAA contract and is not
    required by the spec.

## D5 — Per-submesh classification and transparent instance batching

- **Decision**: Add `Bounds : Gltf.Bounds` to `EnvironmentAsset.LoadedSubmesh`, computed
  at load from its positions. A submesh is blended iff
  `sub.Material.AlphaMode = Gltf.Blend`; masks and opaque materials remain on the opaque
  path. `EnvironmentBatch` gains:
  - `TransparentBuffer : InstanceBuffer.InstanceBuffer` — a separate grow-only instance
    buffer for blended instances, never mixed into the opaque buffer;
  - `TransparentItems : TransparentInstance array` and `TransparentCount : int`, where
    ```fsharp
    [<Struct>]
    type TransparentInstance =
        { Slot : int
          World : Matrix4x4
          Normal : Matrix4x4
          Center : Vector3 }   // world-space centre of the submesh bounds
    ```
  - `TransparentDrawCalls : int`, `LastCameraPos : Vector3`,
    `OpaqueUploadDirty : bool`, `TransparentUploadDirty : bool`.
  The content-dirty registration pass (`registerMap`) counts and registers all live
  submeshes and returns both the opaque and transparent full-scene instance totals;
  buffer and item-array capacities are pre-sized from those totals so camera-only and
  membership-only changes never grow storage. Count and fill split every retained
  submesh range per primitive: blended primitives increment the transparent count and
  append a `TransparentInstance`, opaque/mask primitives keep the existing grouped
  opaque counts and cursor fill. A part with mixed frame/glass primitives therefore
  produces both opaque and transparent work.
- **Rationale**: Splitting per primitive is required by FR-008; `LoadedSubmesh.Bounds`
  gives each blended primitive its own ordering centre rather than sharing a part box.
  A separate buffer and item list keep existing opaque gather, ordering and capacity
  invariants untouched when a scene has no blending (FR-009). Pre-sizing from the
  content-dirty full-scene pass preserves the existing zero-allocation steady-state
  contract.
- **Alternatives considered**:
  - Put transparent instances in the same buffer after opaque data: offsets and growth
    become coupled to two independently changing sets, and camera-only reordering would
    rewrite or overflow the shared range.
  - One draw per transparent instance: simpler render loop but loses the existing
    instancing win; grouping consecutive same-slot instances after sorting preserves
    order while keeping draw calls low.
  - Use the part's `EnvironmentRender.Bounds` as the ordering centre for every submesh:
    ties transparent primitives within one part and is less precise; per-submesh bounds
    is a small load-time cost.
  - Flag masks as transparent too: unnecessary sorting and depth-write loss; masks stay
    in the opaque, depth-writing path.

## D6 — Camera-driven sorting and the gather/upload contract

- **Decision**: Extend `gather` (and `Zone.gatherStatic`) with the current
  `cameraPos : Vector3`. Sorting is a pure, allocation-free insertion sort over
  `TransparentItems[0 .. TransparentCount-1]` ordered by descending squared distance from
  `cameraPos` to each item's `Center` (far to near), stable on equal keys, returning
  whether any reordering occurred. Because the previous order is retained, insertion sort
  is near-linear under normal camera motion. Behaviour:
  - content-dirty or membership-changing frame: rebuild opaque and transparent counts,
    offsets and items; sort the new transparent items; rewrite the transparent staging;
    set `OpaqueUploadDirty` (and `TransparentUploadDirty` when there are transparent
    instances);
  - clean frame with an unchanged camera position: do nothing and return `false`;
  - clean membership but changed camera position and `TransparentCount > 0`: sort the
    existing items in place; if any order changed, rewrite only the transparent staging
    and set `TransparentUploadDirty`; never touch opaque staging or buffers;
  - clean membership, no transparent instances: no work, return `false`.
  `gather` returns true iff either upload flag was set. `upload` uploads only the
  flagged buffer(s) and clears the flags. `reset` clears transparent count/draw calls and
  upload flags without freeing buffers; `release` frees both instance buffers.
  `GameplayScreen.renderScene` passes `state.Camera.Position` to `gatherStatic`.
- **Rationale**: Satisfies FR-003/FR-009/SC-004/SC-005: opaque-only camera sweeps remain
  free, transparent ordering tracks camera motion without touching opaque data, and
  staging upload happens only when the order actually changes. Retaining the previous
  order makes insertion sort cheap in the common movement case while remaining correct
  for arbitrary order. `Vector3` squared distance avoids a square root and needs no view
  matrix.
- **Alternatives considered**:
  - Re-sort and re-upload every frame: simple but uploads unchanged instance data under
    static cameras and does work in opaque-only scenes.
  - Sort by view-space depth of every vertex/surface: more accurate for wide geometry but
    needs per-frame view-dependent work beyond the accepted bounds-centre approximation
    (spec Assumptions).
  - Order-independent transparency / weighted blending: out of scope per spec
    assumptions and significantly more expensive.
  - Sort by whole submesh group only (no per-instance order): overlapping instances of
    the same submesh would composite in arbitrary order, violating US2/SC-002.

## D7 — Draw order and statistics integration

- **Decision**: Add `EnvironmentBatch.renderTransparent` which binds the
  `StaticBlendPipeline`, pushes the shared `viewProj`, and walks the sorted
  `TransparentItems`: consecutive items with the same `Slot` form one instanced run
  drawn through `StaticMesh.drawInstanced` with a binding offset into `TransparentBuffer`.
  `GameplayScreen.renderScene` calls it after the actor loop and before the depth-tested
  editor markers and UI layer. Opaque `EnvironmentBatch.render` is unchanged; transparent
  registry slots have zero opaque count so they are skipped there. `batch.DrawCalls` is
  the opaque group count plus transparent run count; `batch.SubmittedTriangles` includes
  all retained submeshes (opaque, mask and blended), so `FrameStats.DrawCalls` and
  `FrameStats.SubmittedTriangles` include transparency with no `FrameStats` schema
  change.
- **Rationale**: Blended geometry must be after opaque static and animated actors so
  opaque depth is complete and actors seen through glass are already in the target;
  putting it before gizmos/UI keeps editor overlays and 2D UI on top. Reusing
  `StaticMesh.drawInstanced` keeps uniform/sampler binding identical and ensures each
  run pushes its own material (alpha mode/cutoff) and camera light data. Counting runs
  and all triangles satisfies FR-010.
- **Alternatives considered**:
  - Draw transparent before actors: blended surfaces would be overwritten by actors behind
    them because they do not write depth; wrong occlusion.
  - Draw transparent after gizmos/UI: marker/UI blending order would change and overlays
    would be tinted by glass unexpectedly.
  - Keep one draw per submesh group for transparent: loses back-to-front ordering across
    instances.
  - Add new FrameStats fields for transparent counts: not required by FR-010; totals are
    the contract and batch exposes transparent counts for tests/diagnostics.

## D8 — Test seams and fixture updates

- **Decision**: Keep all new logic headless-testable with existing patterns:
  - `TextureCompression.analyzeAlpha` is a pure function over RGBA pixels; cache
    round-trip tests assert `PreparedTexture.Alpha` survives and v2 entries miss.
  - `Texture.effectiveAlphaMode` is pure over `Gltf.Material` and `AlphaClass option`;
    tested for every mode/combination including near-opaque `AlphaPartial` and binary
    `AlphaBinary`.
  - `EnvironmentBatch.sortTransparent` is a pure array sort returning whether order
    changed, tested with handcrafted items and camera positions.
  - `EnvironmentBatch.gather` tests use device `0n` and transparent submesh fixtures;
    every existing `gatherStatic` call site gains a camera position argument.
  - `TestSupport.loadedSubmesh` / `residentAssetFromModel` construct a real opaque
    `Texture.Material` (not `Unchecked.defaultof`, which is null and cannot carry alpha
    mode) and compute submesh bounds from positions; fixture helpers for transparent
    submeshes set `AlphaMode = Gltf.Blend` with valid bindings empty.
  - Shader compilation (`glslc`) and visual checks are manual steps in
    [quickstart.md](./quickstart.md); pipeline creation itself needs a GPU and matches
    the existing manual validation approach.
- **Rationale**: Matches the project's existing headless xUnit and zero-device fixture
  style (spec 113), keeps classification and ordering deterministic, and avoids hidden
  null-reference regressions in existing fixtures when the batch starts reading
  `LoadedSubmesh.Material.AlphaMode`.
- **Alternatives considered**:
  - Test only through the running renderer: slow and non-deterministic; misses pure
    classification/sort boundaries.
  - Leave `Unchecked.defaultof<Texture.Material>` fixtures and guard null at runtime:
    adds a just-in-case fallback for an artificial test state and hides a real missing
    value; fixture data should be valid.

## D9 — Midori School reference classification

- **Decision**: Use the shipped Midori School asset as the acceptance reference and
  document its material facts in acceptance/quickstart checks. Observed facts (validated
  against the local glTF and PNG alpha channels):
  - 91 materials; 19 declare `alphaMode: BLEND`;
  - factor-only glass: `glass01_1.001` and `glass01_1.005` (alpha 0.16),
    `Classroom window glass` (alpha 0.18);
  - texture-alpha glass: `glass01` (alpha ~0.08–0.13), `door01` (~0.17–0.91),
    `window01` (mixed ~0.8 with opaque frame); `glass02` alpha is 250–251/255 (~98%),
    therefore `AlphaPartial` and blended per the exact-alpha clarification;
  - binary cutouts (declared BLEND): `glass01_2.001`, `glass01_1.004`, `fence01_1`,
    `fence01_1_net` → `AlphaBinary` → mask;
  - exactly opaque BLEND-marked materials: `corridor_wall02_1*`, `wall02_1`,
    `window01_1*` and similar → `AlphaOpaque` → opaque;
  - several glass-named materials are declared `OPAQUE` with alpha 1 and remain opaque.
- **Rationale**: These facts make the classification rules and success criteria
  concrete and verify the classification decisions against real content rather than
  synthetic assumptions.
- **Alternatives considered**:
  - Ignore the asset's mislabeled modes and rely on material names: explicitly rejected
    by FR-005.
  - Edit the asset to correct modes: out of scope; the renderer must handle shipped
    assets as authored.
