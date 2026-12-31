# Rendering contract

[Data model](../data-model.md) · [Authoring](authoring.md) · [Editing](editing.md) ·
FR-005–FR-007, FR-011, FR-012, FR-014, SC-002–SC-004

## Techniques, resolution and zero coverage

| Authored surface | Target paint | Resolved entry | Pipeline |
| --- | --- | --- | --- |
| Layered (Imported base) | `None` | `StaticPbr` or `StaticCel` (existing imported base technique) | existing opaque static pipeline |
| Layered (project base) | `None` | `StaticTexturePbr`/`StaticTextureCel`, `Resource = base resource`, `Data0.X = base tile metres` | existing texture opaque pipeline |
| Layered (any base) | `Painted map` | `StaticLayeredPbr`/`StaticLayeredCel`, `LayeredKey = effective definition name`, `PaintKey = target key`, `Data0 = (OriginX, OriginZ, ExtentX, ExtentZ)` | new layered opaque static pipeline |
| Layered (any base) | `Damaged ref` | `StaticDiagnostic` (visible diagnostic; no authored rewriting) | existing diagnostic pipeline |
| Non-opaque / ineligible static or actor | any | rejected at assignment validation; resolver falls back to `StaticDiagnostic` | existing diagnostic pipeline |

- This makes an unpainted target byte-for-byte equal to its corresponding unlayered surface under
  both lighting choices: imported bases use the existing static PBR/cel path; project bases use the
  existing texture surface path.
- `SurfaceResolver` resolution takes the target's paint state and opaque paint key. Map presence,
  Reset Paint, first-stroke undo/redo and layer reload trigger slice refresh; ordinary strokes on an
  existing map do not change the technique/layout and only update the GPU map binding.
- A shared map is interpreted per slot through that slot's effective layered definition. Channels
  disabled in a slot contribute zero weight and the base fills the remainder; a slot's other enabled
  channels still follow proportional replacement.

## Geometry and vertex data

`layered.vert` uses the existing static vertex stream (location 0 position, 1 normal, 2 uv) and the
instance stream (locations 3–9 model/normal rows, location 10 `aData0`), with the existing
`textureInstanceLayout` (`ExtraVectors = 1`).

- `aData0 = (OriginX, OriginZ, ExtentX, ExtentZ)` for a layered entry.
- Outputs: `vWorldPos`, `vWorldNormal`, `vImportedUV = aUV` (imported base's original coordinates),
  `vSplatUV = (aPosition.xz − Origin) / Extent`, and `vMetric` — local XZ physical metric coordinates
  computed with the existing `texture.vert` formula (world model columns 0/2 orthogonalised,
  `d = aPosition.x * X + aPosition.z * Z`, projected on that basis, in metres). Project base and layer
  UVs are `vMetric / TileMetres`; paint map UVs are `vSplatUV` (mesh-local, independent of scale so
  paint follows local features while project textures retain physical tile sizes in metres).
- Instances with the same target/layered definition but different tiles/transforms share a group;
  per-instance map origin/extent and model matrix carry the target-specific data.

## Layer texture arrays and sampler layout

SDL GPU caps texture samplers per shader stage at 16, so the four layer sources are bound as four-slice
2D texture arrays rather than separate sampler sets. Each layered binding has the base material's
normal 2D sampler slots, one `sampler2DArray` per map role for the four layers, and the splat map:

| Lighting | Base 2D slots (order) | Layer array slots (order) | Splat | Total |
| --- | --- | --- | --- | --- |
| PBR | 5: albedo, normal, emissive, roughness, metallic | 5: albedo, normal, emissive, roughness, metallic | 1 (set 2 binding 10) | **11** |
| Cel | 3: albedo, normal, emissive | 3: albedo, normal, emissive | 1 (set 2 binding 6) | **7** |

- Each layer array is a `TextureType2DArray` with exactly four slices in Red, Green, Blue, Alpha order
  (slice 0 = Red … slice 3 = Alpha), so the shader selects a channel with
  `texture(uLayerAlbedoArray, vec3(uv, channelIndex))`. Layer arrays use a repeat sampler; the splat map
  uses a clamp sampler. Disabled channel slots set their layer mode flag to zero and are not sampled.
- **Array preparation**: the common array dimensions are the maximum width and height across the
  enabled channel resources' source images that supply a role (if no channel supplies a role, bind a
  1×1 placeholder array and leave all `hasRole` flags false). Present source images from the retained
  `ProjectTextures` source snapshot are resampled deterministically to the common dimensions (CPU
  bilinear/box resample; no file reads). The GPU format is then selected **once for the entire
  array** from every resampled contributing image, not per image, using Sugoi's existing texture
  format matrix:

  | Role | Compressed | Uncompressed |
  | --- | --- | --- |
  | Albedo | BC7 sRGB | RGBA8 sRGB |
  | Emissive | BC7 sRGB | RGBA8 sRGB |
  | Normal | BC5 linear | RGBA8 linear |
  | Roughness | BC7 linear | RGBA8 linear |
  | Metallic | BC7 linear | RGBA8 linear |

  Use the role's compressed format only when every contributing image is eligible for it (for
  normals, BC5 only when every contributing normal map is BC5-eligible — two same-sized normal maps
  can be BC5 in one case and RGBA8 in another, and a texture array requires one format for all
  slices); otherwise use the role's uncompressed format for every slice. Never substitute a linear
  format for an sRGB display role or an sRGB format for a linear role; sRGB interpretation matches
  Spec 126/`TextureCompression`. Disabled, omitted and neutral placeholder slices are prepared in
  the selected array format. The four **layer** normal decode modes are derived solely from the
  layer normal array's selected format (BC5 → reconstruct Z; RGBA8 → read RGB), with omitted normal
  maps disabled. The **base material's** normal decode mode remains independent and derives from the
  base 2D texture's own format/convention: an RGBA8 layer array MUST NOT force RGBA8 decoding onto a
  BC5 base, and a BC5 layer array MUST NOT force BC5 decoding onto an RGBA8 base. Arrays are created
  with `LayerCount = 4` and uploaded per slice/mip through the new array copy helper; a resource
  whose required source is missing/unreadable makes the layered binding unavailable and draws
  `StaticDiagnostic`.
- **Array cache and memory**: arrays are cached by the actual ordered source resources, role, common
  dimensions and selected format — not by definition name, tile size or lighting — so definitions
  sharing identical layer resources/role reuse one GPU array and unrelated shader or tile edits do
  not rebuild identical pixel data. This cache is required because arrays duplicate resampled source
  pixels: a fully populated four-layer PBR definition adds roughly 27 MiB at 1024², 107 MiB at 2048²
  and 427 MiB at 4096² including mipmaps (BC7/BC5 roles), on top of the existing project texture
  representations. Cache entries are released when their last referencing binding is gone and at
  shutdown.
- **Transactional array rebuilds**: layer-array creation is fallible (GPU memory exhaustion,
  unsupported dimensions, compression or transfer/upload failure). Edits that change affected arrays
  — shared shader/definition edits, texture resource edits, undo/redo and accepted external reloads —
  are transactional: prepare every required replacement array before accepting the edit, keep the
  existing working bindings live until all replacements succeed, and on failure roll back to the
  previous arrays/bindings, keep previously working materials renderable and report an actionable
  diagnostic. An edit is never partly accepted with a previously working field left diagnostic.
- **Imported base mapping**: PBR albedo/normal/emissive use the submesh material bindings; the
  roughness slot holds the glTF metallic-roughness texture and is sampled as `.g` (roughness) and
  `.b` (metallic), matching `static-material.glsl`; the metallic slot holds the white placeholder.
  Imported cel uses albedo only (geometric normal, no emission), matching `static-cel.frag`; its
  normal/emissive slots are placeholders. Imported base sampling (albedo factors, roughness/metallic
  factors, emissive factor/map, normal mode and tangent frame) MUST reuse the exact `static-material`
  conventions so an imported base with a painted map and zero coverage is visually identical to the
  unlayered imported surface, including mirrored-UV normal mapping.
- **Project base/layer mapping**: use the `ProjectTextures.Binding.Bindings` order and semantics
  (`albedo`, `normal`, `emissive`, `roughness` `.r`, `metallic` `.r`). Omitted maps bind the shared
  white placeholder and set their `has*` flags; defaults are geometric normal, roughness `0.8`
  clamped to `0.05..1.0`, metallic `0`, emission black. Cel ignores roughness/metallic per FR-006.
  Project base and layer normals use the signed-determinant tangent frame from `texture-material.glsl`.
- The layered sampler count introduces no hardware capability failure path: 11/7 samplers are within
  SDL's 16-sampler limit and use the existing BC7/BC5/RGBA8 formats already supported by Sugoi's
  texture pipeline (array creation remains fallible per the transactional rules above).
  `SurfaceBinding` reuses one 11-element `GPUTextureSamplerBinding array` and a 512-byte uniform
  staging buffer on the render thread so binding layered draws performs no per-frame allocation.

## Fragment uniform layout (set 3 binding 0, `mat`)

The uniform block is named `mat` and includes the fields required by `common/pbr.glsl` and
`common/cel.glsl` (`uLightDir`, `uLightColor`, `uAmbient`, `uCameraPos`). Fields are packed as
`vec4`s:

| Field | Meaning |
| --- | --- |
| `uBaseColor` | Imported base albedo factor (rgb + alpha) |
| `uFactors` | Imported base metallic, roughness, alpha cutoff, alpha mode |
| `uEmissive` | Imported base emissive factor |
| `uBaseMode` | x = normal mode (0 none, 1 RGB, 2 BC5), y = hasEmissive, z = hasRoughness, w = hasMetallic |
| `uBaseInfo` | x = isProjectBase (0/1), y = base tile metres, z = 0, w = 0 |
| `uLayerMode[4]` | Per channel (Red, Green, Blue, Alpha): x = normal mode, y = hasEmissive, z = hasRoughness, w = hasMetallic |
| `uLayerTile[4]` | Per channel: x = tile metres, y = enabled (0/1), z = 0, w = 0 |
| `uLightDir`, `uLightColor`, `uAmbient`, `uCameraPos` | Existing lighting/camera vectors |

Total 17 vec4s (272 bytes), within the 4 KiB push range. The uniform is pushed once per layered draw
group by `SurfaceBinding`.

## Splat sampling and material blend

1. Sample `uSplatMap` with a clamp-to-edge linear sampler at `vSplatUV`. If either UV coordinate is
   outside `[0,1]`, treat all four weights as zero (base, with no edge smearing/repetition). Map
   weights are RGBA8 normalized; `w = channelWeight / 255`.
2. For the slot's effective layered definition, zero disabled channels and compute
   `baseWeight = max(0, 1 − sum(enabled channel weights))`; clamp the sum so `baseWeight + sum <= 1`.
3. Sample each enabled source (base and layers) at its own UV (imported base original UV; project
   sources metric UV / tile) with the appropriate project/imported semantics and defaults. Project
   layer maps are sampled from the role arrays using the channel index; ignore sources with weight
   zero. A texture's image alpha never changes opacity.
4. Blend material properties **before lighting**:
   - albedo = Σ weight_i × albedo_i (imported base includes its factor; project sources use albedo
     directly, no tint);
   - emissive = Σ weight_i × emissive_i;
   - roughness = Σ weight_i × roughness_i (PBR; clamp to `0.05..1.0`);
   - metallic = Σ weight_i × metallic_i (PBR);
   - normal: decode each contributing source's tangent-space normal with its own normal mode and UV
     tangent basis (imported base uses original UV; project sources use metric UV). The imported
     base uses the exact `static-material.glsl` tangent-frame convention (no signed determinant),
     while project base/layer normals use the signed-determinant `texture-material.glsl` convention;
     transform to world space using `vWorldNormal`, weighted-sum and normalize. Missing/zero-weight
     normal maps contribute the geometric normal. Visual acceptance compares unpainted areas
     (including mirrored UVs) before the first stroke, after painting a patch, and after erasing it.
   - Cel ignores roughness/metallic; its normal/emissive blend uses the same weighted world-normal
     and emission rules for project sources, while the imported base's cel contribution matches the
     existing static-cel appearance (albedo, geometric normal, no emission), so zero coverage remains
     identical to the unlayered imported cel surface.
5. Lighting reuses `pbrLighting`/`celLight` with the blended values. Output is opaque (alpha 1.0);
   neither a texture's image alpha nor the Alpha paint channel changes opacity. Output encoding is
   the existing `pow(color, 1/2.2)` path.
6. Paint and project textures never modify mesh vertices or source images; the splat map is sampled
   in mesh-local coordinates so transforms carry paint with the mesh.

## Batcher, pipelines and GPU paint store

- `EnvironmentBatch.DrawGroup` and its lookup key add `LayeredKey` and `PaintKey` beside the existing
  vertex-buffer/technique/mirrored/resource key. The transparent path treats layered techniques as
  diagnostic (layered surfaces are opaque-only).
- `Gpu.StaticPipelineSet` adds `LayeredPbrOpaque` and `LayeredCelOpaque` (three cull variants each)
  using `layered.vert` + `layered-pbr.frag`/`layered-cel.frag`, `textureInstanceLayout`, depth
  write/test, no blend; release them in `Gpu.destroy`. Existing pipelines/techniques are unchanged.
- `PaintStore` owns one RGBA8 linear **no-mip** GPU texture + clamp sampler per `PaintKey` (created on
  demand when a live target with a painted map resolves). Before the scene pass, it syncs live
  targets: the first render of a map creates/uploads the full payload; a changed map reference
  (undo/redo/load) uploads the full map; an active stroke uploads only the changed sample rectangle
  through a copy-region transfer. A cancelled or failed stroke invalidates any draft upload and
  restores the GPU texture from the stroke-start map (or forces a complete upload) before the next
  displayed frame, even when the committed map reference is unchanged. The store also owns the
  prepared four-slice layer arrays (cached by source set, role, dimensions and format) and exposes a
  binding view (`PaintKey` → texture+sampler), the layered binding view (definition name → base
  bindings, layer array bindings, modes, tiles), and diagnostics for unavailable/damaged entries;
  affected layer arrays are transactionally replaced on accepted library/texture edits, undo/redo and
  external reloads, and released at shutdown.
- `EnvironmentBatch.render` receives the paint binding view alongside the existing project texture
  binding view. For layered groups it looks up the layered binding and paint binding; if either is
  unavailable it draws `StaticDiagnostic` with the engine diagnostic material, never falling through
  to an imported material. It pushes the layered uniform and binds the 11/7 samplers (base slots,
  layer arrays, splat map) using the reusable staging array, then draws the instanced group.
- GPU paint textures/samplers release on target/zone removal and at shutdown in `Shell` before
  `Assets.release` and device teardown. Existing asset residency/accounting and render behaviour for
  imported/window/cel/actor/transparent surfaces remain unchanged.
