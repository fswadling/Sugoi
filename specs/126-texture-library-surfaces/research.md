# Research — reusable texture library and texture surfaces

[Plan](plan.md) · [Spec](spec.md) · [Data model](data-model.md) · [Authoring](contracts/authoring.md) · [Rendering](contracts/rendering.md) · [Image lifecycle](contracts/image-lifecycle.md)

This research resolves the implementation decisions left open by the specification. The governing
simplification is that project texture images are **startup-loaded and immutable for the session**:
no watching, polling, image hot reload, revision coordination or demand-based residency is introduced.
Existing environment residency and prop/actor eager loading are left untouched.

## D1 — Dedicated project texture directory and discovery

- **Decision**: Project texture images live only under the project assets root's `textures/`
  subtree (`assets/textures/`). Discovery scans recursively, returns sorted assets-root-relative paths
  using `/` separators (for example `textures/ground/grass.png`), and accepts the same image
  extensions already used by the sky panorama picker. A missing directory is the expected first-use
  case and yields an empty set.
- **Rationale**: The directory separation is an explicit requirement (FR-002, US1-5, SC-010). Reusing
  the sky discovery shape (`Assets.discoverSkies`) keeps path normalisation and extension rules
  consistent and testable without a GPU.
- **Alternatives rejected**: Scanning all of `assets/` and filtering by extension would make actor,
  environment, prop and sky files selectable by accident. A manifest-indexed image list would reject
  images an author has dropped into the directory but not yet assigned, contradicting FR-013.

## D2 — Startup source image snapshot

- **Decision**: At project open, one pass resolves each discovered image, reads its bytes **once**,
  fingerprints that exact byte array with `TextureCompression.revisionOfBytes`, and decodes the same
  byte array through a byte-based decode helper (`Texture.decodeBytes` in `render/Texture.fs`) rather
  than calling the path-reading `Texture.decode` a second time. Retain the immutable `DecodedImage`
  (width, height, compacted RGBA8) in a store keyed by canonical assets-root-relative path.
  Unreadable files are recorded as unavailable with a reason. Assigned reference paths that were not
  discovered (or are unreadable) remain in the authored library and are reported unresolved. No image
  file is read again during the session.
- **Rationale**: FR-013 requires every readable image to be available for assignment without
  further filesystem access. Keeping the decoded source bytes is what lets a role that was not
  needed at open be prepared later (FR-014) without rereading the file.
- **Alternatives rejected**: Pre-compressing every image for every role at startup wastes startup time
  and VRAM (FR-014 only requires current resources' representations). Retaining only prepared
  GPU/BC7 payloads would make later role selection require filesystem access. Re-reading on selection
  would reintroduce the hot-reload/revision machinery this feature removes.

## D3 — Role-specific preparation from retained source data

- **Decision**: Project texture roles are `Albedo` (base colour), `Normal`, `Roughness`, `Metallic`
  and `Emissive`. Preparation uses the existing device-free `TextureCompression.preparePixels` with a
  `ResidentKey` whose path is the canonical project path, whose revision is the startup content
  fingerprint, and whose interpretation is:
  - `Albedo`, `Emissive` → `Display`
  - `Normal` → `Normal`
  - `Roughness`, `Metallic` → `Numeric`

  Add `Roughness` and `Metallic` cases to `TextureCompression.MaterialRole` mapped to `Numeric`
  (updating `TextureReport` rank/name), and keep `MetallicRoughness` for imported glTF maps. The GPU
  format therefore remains the existing `Display` (BC7 sRGB / RGBA8 sRGB), `Normal` (BC5 or RGBA8
  linear) and `Numeric` (BC7 linear / RGBA8 linear) selection. Roughness and metallic are standalone
  images sampled from the red channel by the shader; they are not packed and never read `.g`/`.b`.
- **Rationale**: This reuses the proven preparation pipeline and derived cache logic in memory; no new
  encoder or GPU format is needed. Two roles with the same interpretation share one representation
  and one GPU texture.
- **Alternatives rejected**: A dedicated single-channel numeric format would reduce memory but adds a
  new format/validation path beyond this feature; using the existing packed `MetallicRoughness`
  interpretation for both maps would produce wrong channel semantics and conflict with FR-004.
- **CPU payload**: `preparePixels` is called on demand (startup for required maps, or editor change for
  a newly selected map) and its result is uploaded immediately. The prepared CPU payload is not
  retained after upload; the retained source image remains the recovery/derivation source.
  Representations already uploaded stay resident as required by FR-014.

## D4 — Eager GPU representations and lifetime

- **Decision**: At project open, for every resource in the loaded texture library, prepare and upload
  every assigned map's role representation. Project representations use a **separate project
  representation table** in `Assets` (`Loader.ProjectTextures`, keyed by `ResidentKey` and
  reference-counted) with its own `ProjectTextureBytes` counter. They never enter `Loader.Textures`,
  never contribute to existing `Loader.ResidentTextureBytes`, and never change the existing asset
  `TextureReport`; existing environment/prop/actor/sky accounting and reporting stay byte-for-byte
  unchanged. A small public acquisition/release pair manages project representatives; `Assets.release`
  releases both tables before device destruction. Representations are kept for the session; selecting
  another startup-loaded image prepares/uploads its representation from retained source data and
  keeps it resident.
- **Rationale**: FR-014 defines eager project texture residency while explicitly requiring the
  existing environment budget/LRU, prop/actor loading and memory accounting to remain unchanged.
  Using a dedicated table keeps one GPU handle/format/sampler owner and one teardown point, lets one
  image used in two roles or resources share one GPU texture by `ResidentKey`, and makes the
  accounting separation structural rather than relying on reporting filters.
- **Alternatives rejected**: Extending the environment LRU budget (the earlier complicated
  implementation) is explicitly out of scope. Adding project entries to `Loader.Textures` would
  change `ResidentTextureBytes` and the asset texture report, violating FR-014's unchanged-accounting
  requirement. Per-role caching keyed by resource+role would duplicate textures for an image shared
  across resources.

## D5 — Resource binding and availability

- **Decision**: A `ProjectTextureStore` keeps, per resource name, the current `ProjectTextureBinding`
  (GPU handles for albedo plus optional maps, presence flags, normal-map encoding mode) or an
  `Unavailable` reason. A binding is available only when every explicitly assigned map has a readable
  startup source image and a resident GPU representation. Omitted optional maps use the existing
  shared white placeholder and presence flags, never an explicit failure. Missing/unreadable maps are
  diagnosed with resource, role and path; the resource record and its references are retained.
  Because the resolved entry carries only the resource name, swapping a resource's image does not
  require re-resolving scene slices: the draw path looks up the current binding by name and sees the
  change on the next frame.
- **Rationale**: FR-012 requires per-resource diagnostics and independent repair while retaining
  references; FR-007 requires a ready edit to appear by the next displayed frame. A name-keyed
  binding table satisfies both without a revision protocol.
- **Alternatives rejected**: Embedding GPU handles in `ResolvedEntry` would require every zone slice to
  rebuild on an image change and would risk stale handles after undo. Falling back to the imported
  model material for an unavailable texture would hide the fault; `StaticDiagnostic` is required.

## D6 — Surface expression, technique and resolved entry

- **Decision**: Extend `Surface.Expression` with `Texture of Resource : string * TileMetres : float32`.
  `WindowFade` remains a wrapper over `Imported` only; a texture cannot be wrapped by a window fade.
  Add `Surface.Technique.StaticTexturePbr` and `StaticTextureCel`. `Surface.validateExpression` checks
  a nonblank resource name and a positive finite tile size. `ShaderLibrary.techniquesForComposition`
  maps texture compositions to those techniques; `requiredPrograms` includes them for unused
  definitions too. `Surface.ResolvedEntry` gains `Resource : string` (empty for non-texture) and
  texture entries put `TileMetres` in `InstanceData.Data0.X`.
- **Rationale**: Keeping resource identity beside the technique is necessary for batching and binding;
  an empty resource keeps existing imported/window entries unchanged. Encoding tile size in the
  existing instance vector reuses the 160-byte instance layout and existing uniform push path.
- **Alternatives rejected**: Encoding resource names into technique variants would create per-resource
  pipelines and violates "resource names never create shader variants". Resolving the resource to a
  GPU handle in `ResolvedEntry` would couple pure resolution to device state.

## D7 — Renderer grouping, shaders and binding

- **Decision**:
  - Extend the static draw-group lookup key from `(vertexBuffer, technique, mirrored)` to include the
    resolved resource name (empty for existing draws). `DrawGroup` carries the resource name; all
    register/count/fill paths use the same key.
  - Add `shaders/texture.vert`, `shaders/texture-pbr.frag`, `shaders/texture-cel.frag` and
    `shaders/common/texture-material.glsl`, compile and copy their SPIR-V with the existing targets.
  - Add opaque cull triplets for texture PBR and texture cel to `Gpu.StaticPipelineSet`, load them in
    `createStaticPipelines`, and release them in `Gpu.destroy`. Texture surfaces are opaque-only; no
    blend/window texture pipeline exists.
  - `texture.vert` uses the existing static vertex inputs and 160-byte instance stream. Bind
    `Data0` at location 10 / byte offset 112; `Data0.x` is `TileMetres`. Compute UVs from the final
    GLSL object-to-world transform columns 0 and 2, orthogonalised, applied to the pre-transform mesh
    position. Pass continuous UVs to a repeat sampler.
  - `texture-pbr.frag` declares five samplers at set 2 bindings 0–4 (albedo, normal, emissive,
    roughness, metallic); `texture-cel.frag` declares three (albedo, normal, emissive). Set 3
    binding 0 is a 128-byte uniform whose first `vec4` is
    `(normalMode, hasEmissive, hasRoughness, hasMetallic)`, followed by light and camera fields.
  - `SurfaceBinding` gains texture uniform push, sampler bind and pipeline selection. `EnvironmentBatch.render`
    receives the project texture store; for a texture group it looks up the binding by resource name,
    binds the five/three samplers and pushes the texture uniform. If the binding is unavailable it
    draws that group with `StaticDiagnostic` and the engine diagnostic material instead of falling
    through to the imported material.
- **Rationale**: This mirrors the existing window-fade static path (instance vector, technique-driven
  pipeline, shared light uniform) and the previously validated rendering contract, while removing
  every image-revision/queue concern. The resource name in the group key prevents two textures on the
  same mesh/technique from sharing a binding accidentally.
- **Alternatives rejected**: Per-resource pipelines or shader variants are unnecessary. Using mesh
  UVs is impossible for the target UV-less geometry (FR-005). A separate render pass would disturb
  existing ordering and transparency behaviour.

## D8 — Fragment conventions

- **Decision**:
  - Albedo: sampled RGB used directly (sRGB texture format decodes to linear; shader does not apply a
    second gamma conversion); alpha ignored and output opaque.
  - Normal: mode 0 = geometry normal, 1 = full RGB tangent-space normal, 2 = BC5 with Z
    reconstruction (existing engine convention). Derive tangent basis from screen-space derivatives
    of world position and UV, orthogonalise against the world normal, and use the signed UV
    determinant to keep mirrored transforms' handedness correct; guard degenerate derivatives.
  - Emissive: sampled sRGB-decoded RGB, added as linear emission before output encoding; black when
    omitted.
  - Roughness: linear red channel clamped to `0.05..1.0` (matching `static-material.glsl`, which
    avoids zero-roughness division by zero in `pbr.glsl` when the normal aligns with the halfway
    vector); default `0.8` when omitted. Tests include an entirely black roughness map.
  - Metallic: linear red channel; default `0` when omitted.
  - Cel uses albedo, normal and emissive; it declares no roughness/metallic samplers and ignores those
    maps, but all assigned maps are still validated for availability.
- **Rationale**: Directly satisfies FR-004 and FR-005 and matches the existing PBR/cel lighting
  helpers. The signed determinant fixes the mirrored-normal defect seen in the earlier implementation.
- **Alternatives rejected**: Re-encoding sRGB in shader double-converts. Treating scalar maps as
  packed metallic-roughness is wrong for standalone images.

## D9 — Manifest format 9

- **Decision**: Bump `projectVersion` from 8 to 9 and add an optional `Textures` collection to the
  project DTO. Missing `Textures` or `None` decodes as an empty library; optional map fields may be
  absent or `None`. `Albedo` is required. Paths are assets-root-relative with forward slashes and must
  begin under `textures/`; blank, absolute, traversal and out-of-directory paths are rejected. Every
  path and resource name must round-trip through Prime's S-syntax codec. `ExpressionDto` gains a
  `Texture of Resource * TileMetres` case. `Surface.TileMetres` is encoded as a float and validated
  positive finite on decode. `Project.Snapshot` gains `Textures`. `sameSnapshot`, `encode`, `decode`,
  `persist`, `persistFrame`, `load`, `loadFrom`, `pollExternal`/`pollExternalWith` and the bundled
  `project.manifest` are updated; unsupported versions are rejected explicitly with no migration.
- **Rationale**: Format 9 is the smallest change that expresses the authored library and preserves
  old-format rejection. Optional collection/fields let an empty library remain usable and mirror the
  existing optional actor/default fields.
- **Alternatives rejected**: Storing texture resources inside shader definitions would prevent
  sharing/rename/use management. A separate texture manifest file adds another file lifecycle and
  reload path contrary to the single project snapshot model.

## D10 — Project-wide validation and reference integrity

- **Decision**: `TextureLibrary` validates names, required/optional map paths and duplicates. Project
  decode validates all shader definitions reference known texture resources, including definitions
  unused by any scenario, and rejects unsupported nesting (`WindowFade` over `Texture`). Scenario
  assignment validation (`ShaderUses`) includes texture eligibility only for opaque static geometry:
  layers/parts/props and material slots are checked for effective inheritors; actor use, window
  fades, cutout and blended submeshes are rejected with location. Unknown resource references fail
  before edits and external reloads. Registration validates refs, geometry eligibility and image
  availability from the startup store and rejects unresolved texture uses with their location.
  Texture use listings and deletion blocking scan every shader definition, including unused ones.
  Rename rewrites every texture terminal in the shader library in the same undoable action.
- **Rationale**: FR-010/FR-011/FR-012 demand atomic references and diagnostics. The existing shader
  library already has the same "directive plus uses" model, so the texture library follows it.
- **Alternatives rejected**: Validating only live scene uses would allow broken saved scenarios and
  unused definitions. Runtime diagnostic-only validation would let registration publish unresolved
  uses.

## D11 — Editing, history and external manifest reload

- **Decision**:
  - Editor texture edits stage the candidate resource/library and any newly required GPU
    representation before committing. Validation checks only newly selected/changed map paths, so an
    unchanged missing map does not block repairing another map (FR-012). A failed validation or GPU
    upload reports resource/role/path/reason and leaves the previous library, bindings, history and
    file unchanged.
  - Add undo steps `SetTextureLibrary` (create/delete/map edit) and `TextureRename` (resource rename
    updates texture library and shader library together). Undo/redo restores the authored values and
    reconciles bindings from the retained startup store; no image decoding or upload is required for
    a previously used representation.
  - Repeat-size drags preview through the existing shader-preview mechanism with transient draft
    values and commit once on release; cancel restores the committed definition.
  - `EditorState.LiveReload` continues to gate external **project manifest** polling. A candidate
    external snapshot is structurally validated, checked for texture references and image
    availability against the startup source store, and any missing GPU representation is uploaded
    before acceptance; failure or upload failure rejects the candidate and preserves state, history
    and the external file at rejection time.
  - **Manifest overwrite policy retained from the existing engine** (no stronger protection is
    introduced): `Project.persistFrame` runs before external polling, so a deliberate local edit
    persisted between polls writes first and the subsequent poll sees its own write (local edit wins
    that race). A rejected external candidate leaves the external file untouched and blocks passive
    write retries; a later deliberate local edit (including a texture/shader/scenario edit or
    undo/redo) clears the block and may overwrite the rejected external file, matching the existing
    regression test. An external candidate observed before any local commit is validated and either
    accepted (with existing history-clearing semantics) or rejected under this policy.
  - `Shell`/`ScreenManager` open the startup image store once after the project snapshot loads (after
    the shared asset manager exists) and install the snapshot's texture library. External reloads do
    not re-run image discovery.
  - Textures panel offers create/rename/map edit/clear/delete, assigned paths and status, uses, and
    Open in Textures. No new MCP editing API is added; existing scenario commands use the same
    validation.
- **Rationale**: FR-008/FR-009/FR-011/FR-015 require one-step undo, no idle writes and credential-
  preserving failure. Keeping external manifest reload (without image watching) matches the spec
  clarification.
- **Alternatives rejected**: Re-discovering images on external manifest reload would contradict the
  startup image snapshot and reintroduce file watching concerns.

## D12 — Textures panel omits image previews

- **Decision**: The Textures panel shows each assigned map's path and status only. It does not
  render image previews and adds no native image helper, preview-handle lookup, thumbnail generation,
  upload, cache or cleanup path. `ProjectTextures.release` still frees store-owned representation
  references before `Assets.release`/device teardown.
- **Rationale**: Panel image previews add a native bridge, source-alpha interpretation differences
  and extra lookup/cleanup paths without being needed to choose or validate a map. Paths plus
  per-role status and diagnostics distinguish omitted, unreadable and unavailable maps.
- **Alternatives rejected**: Direct resident-handle reuse needs a native ImGui image bridge and
  preview-specific alpha handling; decoding images for previews from disk would violate "no file
  reads after open"; a thumbnail cache adds allocation, ownership and cleanup complexity.

## D13 — Diagnostics and failure reporting

- **Decision**: Use `Diagnostics.reportf` for startup reports (unreadable image path, upload failure
  resource/role/path) and follow existing editor error conventions for rejected edits. A startup
  resource with any unavailable assigned map renders the diagnostic material and is not considered
  ready for registration; unrelated resources continue normally. **GPU upload success is verified at
  every fallible stage**, not only around `Texture.createFromPrepared`: GPU texture handle creation
  and sampler creation (`render/Texture.fs`), staging transfer-buffer creation and mapping
  (`render/Gpu.fs`), command-buffer acquisition, copy-pass creation/begin, and the
  `SDL.SubmitGPUCommandBuffer` result must all be checked. Any failed stage is reported as an upload
  failure, cancels/aborts the batch as appropriate, releases partially created GPU resources
  (texture/sampler/staging/buffer handles) and rolls back partial acquisitions. The checked upload
  helpers in `render/Texture.fs`/`render/Gpu.fs` (T010) include injectable failure hooks/stand-ins at
  each stage (texture allocation, sampler creation, staging create/map, command-buffer acquisition,
  copy-pass creation, submission) so tests prove no editor change commits and no external candidate
  is accepted on failure. The process does not crash for a bad image (expected failure path), while
  inconsistent ownership/refcount states remain program errors (`failwithf`).
- **Rationale**: FR-012/FR-015 specify per-resource recovery and identifiers; the existing asset
  loader already treats image failures as expected and uses diagnostics for them. Checked upload
  stages are required because silent SDL failure results would otherwise let a broken upload appear
  to succeed and commit an editor change.
- **Alternatives rejected**: Silently substituting a default map for an explicitly assigned broken
  one would hide a missing asset and violate the explicit-vs-omitted distinction.

## D14 — Explicit non-goals / no refactor

- **Decision**: Do not introduce image watchers, polling, generations, revalidation sets, `FromPoll`,
  demand eviction, pinning or shared GPU residency accounting for project textures. Do not alter
  environment LRU accounting or prop/actor loading. Do not add blending, masks, painted layers, grass,
  extra mapping modes or MCP texture-editing tools.
- **Rationale**: These were the source of the previous implementation's complexity and are expressly
  deferred by the spec and clarifications. Minimalism (Constitution I) requires the smallest
  mechanism that satisfies the startup-loaded session.
- **Alternatives rejected**: Reusing the environment LRU mechanism now was explored and deferred; the
  spec records it as a later feature.
