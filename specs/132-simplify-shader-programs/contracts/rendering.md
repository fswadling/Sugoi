# Rendering contract — Simplify shader programs

## Program → technique → pipeline mapping

Gltf alpha mode (`Opaque`, `Mask`, `Blend`) is a material property. `Blend` in a channel
definition is a splat-map layer role and is a different concept; the two are evaluated
independently, as the current renderer does.

**Precedence** — selection validity first (`StaticDiagnostic` for an unresolved or damaged
selection), then program and geometry, then ground kind, then consumed-map damage. A `Standard`
ground is **layered** when at least one `Blend` channel carries a texture or when `Roughness` or
`Metallic` is `Some` (constant or painted); otherwise it is **plain**. Target paint never selects
the technique: a plain ground resolves to `StaticPbr` or `StaticTexturePbr` whatever is painted on
its maps, and binds no paint array, leaving those samples dormant. An extra map cannot carry a
texture and its channels are `Independent`, so it can affect the technique only through a painted
`Roughness`/`Metallic` binding — which already makes the ground layered.

| Program | Submesh condition | Technique | Vertex / fragment shaders | Pipeline |
| --- | --- | --- | --- | --- |
| `Standard` | imported base, plain ground, any alpha mode (`Gltf.Opaque`/`Gltf.Mask` → `PbrOpaque` with the alpha-test uniform; `Gltf.Blend` → `PbrBlend`) | `StaticPbr` | `static.vert` / `static.frag` | `PbrOpaque` / `PbrBlend` |
| `Standard` | project base, plain ground, `Gltf.Opaque` only (masked or blended project textures stay `StaticDiagnostic`, as today) | `StaticTexturePbr` | `texture.vert` / `texture-pbr.frag` | `TexturePbrOpaque` |
| `Standard` | layered ground, `Gltf.Opaque` | `StaticLayeredPbr` | `layered.vert` / `layered-pbr.frag` | `LayeredPbrOpaque` |
| `Standard` | project base or layered ground on `Gltf.Mask` or `Gltf.Blend` | `StaticDiagnostic` | `static.vert` / `static.frag` | `PbrOpaque` |
| `Window` | `Gltf.Blend` submesh with valid bounds | `StaticWindowPbr` | `window.vert` / `window.frag` | `PbrWindow` |
| `Window` | `Gltf.Blend` submesh with invalid bounds | `StaticWindowPbr`, fade suppressed (`Data0.W = 0`, zero bounds) | `window.vert` / `window.frag` | `PbrWindow` |
| `Window` | any non-`Gltf.Blend` submesh | `StaticPbr` | `static.vert` / `static.frag` | `PbrOpaque` / `PbrBlend` |
| `Grass` | opaque submesh (always layered) | `StaticLayeredPbr` + grass source | `layered.vert` / `layered-pbr.frag` + `grass.vert` / `grass-pbr.frag` | `LayeredPbrOpaque` + `GrassPbr` |
| `Grass` | non-opaque submesh | `StaticDiagnostic` | `static.vert` / `static.frag` | `PbrOpaque` |
| `AnimeActor` | actor body / face | `ActorCel` | `mesh.vert` / `cel.frag` | `ActorPipelineSet.Cel` |
| `AnimeActor` | actor outline | `ActorOutline` | `mesh.vert` / `outline.frag` | `ActorPipelineSet.Outline` |
| any static | unresolved or damaged selection, or a damaged **consumed** map | `StaticDiagnostic` | `static.vert` / `static.frag` | `PbrOpaque` |
| `AnimeActor` | missing/damaged actor selection | `ActorCel` | `mesh.vert` / `cel.frag` | `ActorPipelineSet.Cel` (diagnostic material and light) |

- **Constant bindings select the layered path.** `SurfaceResolver.hasActiveParameterBinding` keeps
  its meaning: a `Standard` definition with `Base = Imported`, all channels `Unused` and
  `Roughness = Constant 0.2` is layered and resolves to `StaticLayeredPbr`, using the existing
  zero-coverage binding (no paint key, shared zero sampler) exactly as today. Only a plain ground
  falls back to `StaticPbr`/`StaticTexturePbr`.
- **Unsupported transparency stays refused.** A project-texture or layered ground on a non-opaque
  submesh (`Gltf.Mask` or `Gltf.Blend`), and `Grass` on any non-opaque submesh, resolve to
  `StaticDiagnostic` (existing rule). A project texture therefore requires `Gltf.Opaque`; an
  imported base accepts every alpha mode (`Gltf.Opaque`/`Gltf.Mask` on `PbrOpaque` with the
  alpha-test uniform, `Gltf.Blend` on `PbrBlend`).
- **Consumed maps and diagnostic damage.** A layered draw consumes Primary (weights and M0, bound
  as a zero layer when Primary has no asset) and the source map of every painted `Roughness`,
  `Metallic` and grass binding. **Grass bindings consume only while the effect is enabled**: a
  disabled grass effect (`Enabled = false`) keeps its bindings validated, its paint retained and
  its maps protected from removal, but the ground draw reads neither its grass-only layers nor
  diagnostic damage from them. Only a damaged **consumed** map forces `StaticDiagnostic`. A
  damaged map that nothing consumes — a dormant extra map, or any map on a plain ground — is
  ignored by rendering: the surface draws normally, its samples stay untouched, and the paint
  panel's damaged-map recovery still reaches it.
- **Diagnostics render on the PBR path.** `StaticDiagnostic` leaves the deleted cel pipeline:
  `render/SurfaceBinding.fs` sets `samplerCount StaticDiagnostic = 4u` and
  `staticPipeline StaticDiagnostic` returns `pipelines.PbrOpaque`; `diagnosticMaterial` keeps
  zeroing `HasAlbedo`/`HasNormal`/`HasMetallicRoughness`/`HasEmissive` and forces
  `AlphaMode = Opaque`, so the PBR shader samples nothing and draws the conspicuous base colour.
  The existing `bind` guard that skips sampler binding when the diagnostic material has no
  bindings is retained (the pipeline layout still declares four). Missing actor shaders keep the
  skinned diagnostic path (`ActorRender` diagnostic appearance → `ActorCel` with the diagnostic
  material and lighting) and never resolve to `StaticDiagnostic`.
- Inside direction for `StaticWindowPbr` comes from the definition's `Window.Inside`, overridden by
  the resolving assignment's `Overrides.Inside` when present.

## Removed pipelines, techniques and shaders

- `Surface.Technique`: `StaticCel`, `StaticWindowCel`, `StaticTextureCel`, `StaticLayeredCel` are
  removed. `GrassPipelineSet.GrassCel` is removed (`GrassPipelineSet` keeps only the PBR grass
  pipeline, or becomes a single pipeline value).
- `StaticPipelineSet`: `CelOpaque`, `CelBlend`, `CelWindow`, `TextureCelOpaque`,
  `LayeredCelOpaque` are removed. `PbrOpaque`, `PbrBlend`, `PbrWindow`, `TexturePbrOpaque`,
  `LayeredPbrOpaque` remain. `PbrOpaque` now also renders `StaticDiagnostic`; no pipeline is added.
- `ActorPipelineSet` (`Cel`, `Outline`) is unchanged and still renders both `AnimeActor` and the
  skinned diagnostic appearance.
- Deleted shader sources and binaries: `static-cel.frag(.spv)`, `texture-cel.frag(.spv)`,
  `layered-cel.frag(.spv)`, `window-cel.frag(.spv)`, `grass-cel.frag(.spv)`.
- `common/grass.glsl`: `grassCelBand` removed. `common/cel.glsl` and `cel.frag`/`outline.frag` are
  retained for `AnimeActor`; `mesh.vert` and the skinning path are unchanged.
- Sampler counts adapt to the removed variants: `StaticDiagnostic` becomes 4 (was 1 on cel),
  `StaticPbr`/`StaticWindowPbr` 4, `StaticTexturePbr` 5, `StaticLayeredPbr` 11; `StaticCel`,
  `StaticWindowCel`, `StaticTextureCel`, `StaticLayeredCel`, `ActorCel`, `ActorOutline` entries go
  with their techniques (actor counts stay 1).
- Replace the 2D paint texture with a 2D array at the same sampler slot. Preserve
  sampler counts: layered PBR 11 samplers, static/texture/window unchanged, actor cel/outline
  unchanged.

## Paint arrays and binding indices

- For a layered or grass draw, resolve the union of consumed map IDs (Primary plus every painted
  binding's source map); a plain-PBR draw binds no paint array. Use compact array layers: layer
  zero is **always** Primary (a zero layer when Primary has no paint asset), and consumed extras
  follow in one canonical order — ascending canonical lowercase
  GUID string, compared ordinally — so slice indices, batch keys and cache keys are deterministic
  across runs and platforms. Encode absent extra samples as zero coverage, bind a shared zero array
  when nothing is painted (no persistent asset is needed for a zero layer), and exclude dormant
  maps (maps that no blend texture and no binding consumes). An extra-only stroke must work before
  Primary has ever been painted. Resident layers track only consumed maps, so unused
declarations and duplicated definitions allocate no layers; a cancelled preview returns to its
pre-preview residency once its replaced resources retire, with no growth across repeated previews.
- Replace the paint samplers in grass.vert and common/layered-material.glsl with sampler2DArray,
  including fallback resources. Keep layer material texture arrays separate. Use the existing
  local-XZ UV, clamping, filtering and zero outside the target footprint for every slice.
- Pack the painted binding's y lane as 4 × slice + channel (RGBA indices 0–3). Reserve −1
  for missing coverage and branch before indexing. Evaluate the zero endpoint in this case,
  including OriginalMaterial. Constant modes bypass lookup. Keep CPU evaluation in sync.
- In layered-pbr.frag use Primary for weights and select each scalar's own source for evalBinding.
  In grass.vert evaluate the 21 scalar bindings at the undeformed root and pass only Primary coverage to vCoverage
  for surface colour and far fade. Reuse samples for shared slices, including the single-map
  case. Unused extras incur no texture fetch. Preserve density bounds and culling.
- Resolve indices outside the draw loop. Key batches, snapshots and uploads by the ordered
  mapping and sample identities, including preview revisions. On paint or undo update the
  affected slice. Rebuild the remap and bindings together when membership changes. Retire
  replaced resources through existing lifetime management. Never persist slice indices.
  Verify zero, primary-only and multiple-layer array views on the reference backend.

## Layered ground binding (same uniform size)

- `LayeredMaterialUniform` (`set = 3, binding = 0`, 320 bytes) is unchanged: `uBaseColor`,
  `uFactors`, `uEmissive`, `uBaseMode`, `uBaseInfo`, `uLayerMode[4]`, `uLayerTile[4]`, `uLightDir`,
  `uLightColor`, `uAmbient`, `uCameraPos`, `uChannelRole`, `uRoughBinding`, `uMetalBinding`.
- Primary channel definitions drive the existing vectors:
  - `uLayerTile[c].y` = 1 only for a `Blend` channel with a texture; `x` = its `TileMetres`.
  - `uChannelRole[c]` = 0 for `Blend`, 1 for `Independent` **and** `Unused` (no texture, no
    declaration, no consumer, so `splatWeights` gives it zero weight and it is excluded from
    blending). This is a renderer exclusion only: in the paint system `Unused` declares no role
    and leaves the map's retained role untouched (see D10 and the authoring contract).
  - Keep primary weights and albedo math. Route scalar samples through the indices above.
- `Window`'s instance vectors (`Data0..Data2`: bounds min/max, inside direction) are unchanged.

## Grass uniform layout and evaluation

Use explicit fixed-size uniforms. Update both GLSL stages, F# staging buffers, push lengths,
test mirrors and batch hashes together. All byte offsets are relative to their own block.

| GrassDraw vertex slot 0 | Contents |
| --- | --- |
| 0–207 | Existing model, normal matrix, view projection and camera/time |
| 208–303 | Density, Height, Width, Curvature, Variation, WindResponse |
| 304–383 | MaxSlopeDegrees, ClumpBrightness, ClumpContrast, ColourGrouping, ColourPatchScale |
| 384–463 | RootShadeSparse, RootShadeDense, TipLighten, Transmission, LeafGain |
| 464–543 | PerBladeLean, CurvatureLean, ClumpLean, DiffuseFloor, SlopeBias |
| 544–623 | wind, quality, mapFootprint, maxExtents, densityScale |

GrassDraw totals **624 bytes**. Each scalar occupies one vec4 in listed order, starting at
208 + 16 × index. Use (0, −1, 0, value) for Constant and (1, packed source, zero, full)
for Painted. Preserve the existing density scale factors. Set the paint flag for any of the 21 painted controls or an active texture layer. Preserve the metric UV flag. Retire the old
packed lean and colourClump lanes and densityScale.z slope bias. Keep maxExtents.y as the
precomputed constant slope cosine. Keep quality.w zero. `maxExtents.w` carries the
eligibility-stage paint-slice bitmask and `densityScale.z` the appearance-stage bitmask (24-bit
integers, exact in float32; bit *n* is paint-array layer *n*). The CPU computes both once in
`prepareDrawData`: eligibility covers the primary layer when the paint flag is set plus the
slices painted Density and MaxSlopeDegrees read; appearance covers the remaining painted
bindings' slices except any already in the eligibility mask, so shared slices are sampled once.

- Resolve density and maximum slope before rejection. For painted slope interpolate degrees
  first, then use cos(radians(degrees + 0.01)) with the existing upward normal test.
  Do not reject candidates using a constant cutoff when the limit is painted.
- For selected blades sample the appearance-only slices once, then evaluate the other settings
  from the same local root UV. Each required slice is sampled at most once per vertex invocation
  (eligibility slices are reused by appearance bindings); constant bindings and missing slices
  require no paint lookup.
  Feed the four colour controls into the existing clump equation. Reconstruct the lean vector
  in (CurvatureLean, ClumpLean, LeafGain, PerBladeLean) order and apply SlopeBias to the
  lighting normal. Retain wind bend and the existing shape, density and distance equations.
- Replace vDensity at location 9 in both stages with a flat vec4 carrying density-mixed
  root shade, TipLighten, Transmission and DiffuseFloor. Mix sparse to dense root shade with
  the same clamped density factor as before. Initialise outputs on the rejected path too.
  Preserve vClump and primary vCoverage. No per-fragment lookup of grass control maps.
- GrassFragment (fragment slot 1) totals **64 bytes**. Four vec4 lanes store colourMode,
  tint, custom and warmTint at 0, 16, 32 and 48. Remove the old shading and banding lanes.
  Use the flat values for the root-to-tip gradient, transmission gain and diffuse floor.
  Preserve directional and view dependence, the spec 131 direct-light division by π and far fade.
- Include every binding mode, source and endpoint in the relevant snapshot and preview keys.
  Refresh lighting and colour without rebuilding the candidate lattice or changing root IDs.
  A source can drive multiple controls. The maximum union is Primary plus 21 grass and two
  material source maps (24 layers). Test all distinct sources and missing slices. No fixed
  limit on declaration count follows from this bound.

## Upstream material behaviour (unchanged)

- Base colour/normal/roughness/metallic/emissive sampling for imported, project-texture and layered
  bases; alpha-mode eligibility and `Blend`/opaque handling; window fading from the inside
  direction; actor skinning, face-region lighting, outline pass and animation are unchanged.
- Missing/damaged selections and paint keep the diagnostic material, the invalid-technique
  diagnostics and the recovery flows, now on the PBR path for static surfaces.
- This contract removes static cel rendering without removing any technique a supported program
  still needs; `Surface.Technique` is the single list of techniques, and `ShaderLibrary` no
  longer carries a `requiredPrograms` projection (D13).

## Non-goals

No shader generation, runtime shader compilation, new passes, additional sampler slots, cross-map blending, new
post-processing, water or new visual effects. New styles are new programs, not new modifiers of the
four here.
