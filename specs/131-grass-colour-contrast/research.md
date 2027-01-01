# Research — Configurable grass colour contrast

## D1. One authored contrast record over the existing shading record

- **Decision**: Add `[<Struct>] GrassContrast` in `core/Grass.fs` holding the four clump colour
  fields, `WarmTint : Vector3` and the existing `GrassShading` record as `Shading`, and add
  `Contrast : GrassContrast` to `GrassEffect`. `defaultContrast` uses `defaultShading` unchanged.
- **Rationale**: Spec 130 already defined and validated `GrassShading` with pure reference mirrors
  and headless tests. Wrapping it keeps one authored value object on the existing `GrassEffect`
  (inside `Surface.LayeredSurface.Grass`), so every placement, zone, preview and registered scenario
  inherits the settings by construction and no new entity or inheritance path is needed. A flat
  20-field record in `GrassEffect` would duplicate `GrassShading` and force its validation to be
  rewritten; a new top-level definition type would widen the schema needlessly.
- **Alternatives considered**: a second `GrassContrast`-only authored type beside `GrassEffect`
  (rejected: two places to inherit and persist); folding the four clump fields into `GrassShading`
  and renaming it (rejected: churns spec 130's tested field names and reference functions for no
  gain); per-definition editor state without persistence (rejected: spec FR-007 requires round-trip).

## D2. Exactly two new uniform lanes

- **Decision**: `GrassDraw` (vertex) grows 400 → 416 bytes with one new `vec4 colourClump` at byte
  400 = `(ClumpBrightness, ClumpContrast, ColourGrouping, ColourPatchScale)`. `GrassFragment`
  (fragment) grows 80 → 96 bytes with one new `vec4 warmTint` at byte 80 = `(WarmTint.rgb, 0)`. The
  thirteen `GrassShading` values already travel: `densityScale = (1/candidate, 1/400, SlopeBias, 0)`,
  `lean = (CurvatureLean, ClumpLean, LeafGain, PerBladeLean)`, `shading = (RootShadeSparse,
  RootShadeDense, Transmission, TipLighten)`, `banding = (BandLow, BandHigh, BandSoftness,
  DiffuseFloor)`.
- **Rationale**: Minimal block growth; SDL_gpu uniform slots are pushed by byte size, so only the
  two staging arrays (`400 → 416`, `80 → 96`) and the two push sizes change, matching how spec 130
  grew the blocks. `render/Grass.fs` reads `effect.Contrast` (replacing `Grass.defaultShading` at the
  push site), so preview and draw paths agree automatically because both carry the effect.
- **Alternatives considered**: repacking shading lanes to make room (rejected: needless offset churn
  for existing verified lanes); moving `warmTint` into an existing lane's unused `w` (rejected: `w`
  is used by `featureFlags`/`mapFootprint` or the shading tuple; a new lane is clearer and keeps
  offsets append-only).

## D3. Ranges and validation

- **Decision**: Document and enforce these ranges (default in brackets):
  `ClumpBrightness 0.5..1.25 [0.88]`, `ClumpContrast 0..0.75 [0.24]`, `ColourGrouping 0..1 [0.6]`,
  `ColourPatchScale 0.02..1.0 [0.18]`, `WarmTint` components `0..1 [(1.00, 0.85, 0.60)]`;
  shading: `RootShadeSparse 0.01..1.0 [0.78]`, `RootShadeDense 0.01..1.0 [0.40]`,
  `TipLighten 1.0 (exclusive)..3.0 [1.18]`, `Transmission 0..2 [0.55]`, `LeafGain 0.01..8 [1.60]`,
  `PerBladeLean 0..0.5 [0.10]`, `CurvatureLean 0..2 [0.45]`, `ClumpLean 0..2 [0.45]`,
  `BandLow 0.01..0.99 [0.58]`, `BandHigh 0.01..0.99 [0.78]`, `BandSoftness 0.001..0.5*spacing [0.06]`,
  `DiffuseFloor 0..0.95 [0.15]`, `SlopeBias 0..8 [3.00]`. `validateContrast` checks the colour
  clump fields and tint, then `validateShading`, which gains the upper bounds above. A module-init
  fail-fast guard asserts `validateContrast defaultContrast`. `validateEffect` calls
  `validateContrast effect.Contrast`, so definition load/validation rejects invalid authored values
  through the existing `ShaderLibrary`/`Surface.validateLayeredSurface` path.
- **Rationale**: Spec FR-006 requires values finite and inside their documented range with the
  ordering invariants that spec 130 already enforces (`Sparse > Dense`, `TipLighten > Sparse > Dense`,
  `BandLow < BandHigh`, `softness < half spacing`, `DiffuseFloor < 1`). The upper bounds make "the
  documented range" the same thing the editor shows and the validator enforces; every default sits
  comfortably inside. The clump multiplier is additive (`ClumpBrightness + ClumpContrast * field`),
  so the ceiling binds on the sum: `0.5..1.25` and `0..0.75` keep it in `0.5..2.0` across every
  allowed combination (default `0.88..1.12`), which is what makes the spec edge case (no black or
  white clumps) a guaranteed property rather than an aspiration. The spread still allows a ≥ 1.4×
  brightness ratio at any brightness the author picks (worst case `2.0 / 1.25 = 1.6`), so SC-002
  holds across the range.
- **Alternatives considered**: unbounded validation like spec 130's lower-only checks (rejected:
  spec FR-006 needs a documented range, and an authored value has no natural cap); brightness
  `0.5..1.5` with contrast `0..1` (rejected: the sum reaches 2.5 and can blow clumps out to white,
  contradicting the readable-spread edge case); brightness `0..2` (rejected: full black/white
  clumps).

## D4. Default fidelity is exact

- **Decision**: `defaultContrast` values are byte-for-byte the constants removed from the shaders
  and `defaultShading` (`0.88, 0.24, 0.6, 0.18, (1.0, 0.85, 0.6)` plus spec 130's defaults). The
  shader-side defaults disappear; the uniforms always carry the authored values.
- **Rationale**: Spec FR-005 and SC-001 require pre-change and post-change captures to match with
  no repaint or manifest edit. Because the effect always carries `defaultContrast` when unset
  (format 12 load, fresh definitions), the rendered result is bit-identical for default settings.
- **Alternatives considered**: keeping GLSL fallbacks alongside the uniforms (rejected: dead code
  and a second source of truth); a shader-side `#define` default block (rejected: same).

## D5. Colour clump math and its reference mirror

- **Decision**: `grassColourClump(vec2 worldXZ, float scale)` in `common/grass.glsl` takes the
  authored patch scale and keeps the fixed offset `(23.7, 11.3)` and seed `19.0`; `grassClump`
  keeps its fixed `0.21` frequency (shape grouping is not a colour contrast setting). `grass.vert`
  computes `colourField = grassColourClump(localPos.xz, draw.colourClump.w)`,
  `colourClump = mix(clump, colourField, draw.colourClump.z)` and
  `vClump = mix(1.0, draw.colourClump.x + draw.colourClump.y * colourClump, variation)`. A pure
  reference mirror `clumpColour (contrast: GrassContrast) (colourClump: float32) (variation: float32)`
  returns `mix 1.0 (brightness + contrast * colourClump) variation`.
- **Rationale**: The math is a linear remap of the existing expression, so a pure mirror makes the
  acceptance ratios headless-testable without a GPU: at minimum contrast every clump shares the
  same multiplier; increasing contrast widens the spread monotonically; the identity at `variation
  = 0` is preserved. Keeping offset and seed fixed avoids inventing controls that are not contrast.
- **Alternatives considered**: exposing the noise offset/seed (rejected: authoring noise
  coordinates has no visual meaning); moving the colour clump fields into a separate uniform block
  (rejected: same block is pushed every draw already).

## D6. Warm tint and transmission

- **Decision**: Replace the duplicated `vec3 warm = vec3(1.0, 0.85, 0.6)` in `grass-pbr.frag` and
  `grass-cel.frag` with `grassParams.warmTint.rgb`, pushed from `effect.Contrast.WarmTint`.
  Transmission strength keeps its existing `shading.z` lane.
- **Rationale**: Spec FR-004 makes the backlight's strength and colour adjustable; the strength is
  already uniform-driven, and the tint is the only colour literal left in both fragment stages.
  Spec SC-003's "transmission at minimum removes the glow" and "tint changes only glowing tips"
  both fall out of the existing `warm * transmission` term.
- **Alternatives considered**: a separate tint per lighting style (rejected: spec keeps one value
  and FR-009 requires both styles honour it).

## D7. Persistence: format 13 with a one-time format 12 default path

- **Decision**: Bump `projectVersion` to 13. Add `GrassShadingDto` (13 required float fields),
  `GrassContrastDto` (the four floats, `WarmTint : Vec3Dto`, `Shading : GrassShadingDto`) and an
  optional `Contrast : GrassContrastDto option` on `GrassDto`. Loading accepts `Version = 12`
  (`Contrast = None` → `Grass.defaultContrast`) and `Version = 13` (`Contrast` required; a missing
  contrast block fails naming the definition). A `GrassContrastDto` missing one of its own fields
  fails decode through the existing symbolic-expression error path, whose decode context already
  names the enclosing fields and owner, and the definition name is threaded into the grass
  conversion so the message names both the definition and the setting. Encoding always writes
  `Version 13` and a present `Contrast`; the bundled `project.manifest` is rewritten at format 13.
- **Rationale**: The clarification answer requires pre-change projects to open with defaults while
  a newer-format file missing a setting is refused; the version gate is the only reliable way to
  distinguish those, and optional DTO fields already decode as `None` when absent (as
  `ActorSettings` and `DefaultActorShader` do). Range and ordering validation happens in
  `validateContrast` via `validateEffect` when the library is built, so an out-of-range file is
  refused at load with the definition named, never clamped.
- **Alternatives considered**: migrating format 12 files on disk (rejected: the project's existing
  convention is "not migrated"; loading defaults then saving 13 achieves the same result on the
  author's next save); a required `Contrast` field with a separate version-12 DTO type (rejected:
  duplicating the whole DTO tree for one optional sub-record).

## D8. Editor controls and reset

- **Decision**: In `SurfaceEditor.drawGrass`, after the existing colour-mode/tint/custom controls,
  draw three labelled groups as drag rows using the existing `dragBindingValue` helper and
  `commitGrass`/`previewGrass`: **Colour contrast** (average brightness, contrast, patch scale,
  shape grouping), **Shading contrast** (sparse root shade, dense root shade, tip lighten,
  transmission, backlight colour via `ImGui.colorEdit3`, minimum direct light, band low, band high,
  band softness), **Lighting shaping** (curvature lean, clump lean, leaf gain, per-blade lean, slope
  bias). Rows show the documented range in their label text as the existing grass rows do. Add one
  `Reset contrast to defaults` button that commits `{ effect with Contrast = Grass.defaultContrast }`
  through `commitGrass`, and does nothing (no history entry, no write) when it already equals the
  defaults. Controls draw whether or not grass is enabled.
- **Rationale**: Reuses the exact preview/commit machinery the binding rows already use (live
  preview while dragging, one shared-definition undo step on release, validation diagnostics naming
  the definition). A table attribute (label, getter, setter, speed, minimum, maximum) keeps all
  fifteen rows declaration-driven in the project's flat style. Reset is one button over one record
  assignment, and the existing `Enabled` checkbox already leaves the rest of the block visible.
- **Alternatives considered**: a generic settings framework keyed by name (rejected: spec I
  Minimalism); per-control reset buttons (rejected by clarification answer); including reset of
  bindings/colour mode/slope (explicitly excluded by FR-007).

## D9. Geometry, selection and frame-responsiveness invariance

- **Decision**: Only the two uniform lanes and the fragment/vertex expressions that read them
  change. `GrassContrast` is read by no candidate, directory, selection, wind or paint function, and
  `GrassEffect`'s existing fields are untouched; edits go through the existing shared-definition
  edit command so the next frame's uniform push carries the new values without touching patch
  residency. Tests assert that changing contrast leaves candidate lattice density, selection
  thresholds and binding evaluation identical.
- **Rationale**: Spec FR-008/SC-006 demand no regeneration; the contrast values are only consumed at
  draw time, so the existing per-frame push already gives next-frame visibility. Colouring is applied
  after the colour-mode selection (`base = ...; base *= vClump`), so all three colour sources inherit
  the authored contrast exactly as they do today.
- **Alternatives considered**: invalidating grass caches on contrast edits (rejected: unnecessary
  and would cause the regeneration stall SC-006 forbids).

## D10. Testing and acceptance strategy

- **Decision**: Headless tests in `test/GrassTests.fs` cover `GrassContrast` defaults matching the
  documented constants, `validateContrast` rejecting every out-of-range and ordering violation
  (mirroring the existing shading table), `clumpColour` identity at zero variation, uniformity at
  zero contrast (all values equal), monotonic spread with increasing contrast, and the SC-002
  ratios computed from the mirror (minimum ≤ 1.05, maximum ≥ 1.4 between extremes).
  `test/GrassIntegrationTests.fs` covers format 13 round-trip of edited contrast, format 12 text
  loading with defaults, format 13 text without `Contrast` refused, a `Contrast` record missing one
  field refused, and out-of-range values refused naming the setting. `test/ProjectTests.fs` updates
  the version-gate expectations (11 rejected, 12 accepted, 13 written). Shader-side behaviour and
  live editor response are accepted visually with `quickstart.md` fixtures; shader binaries are
  recompiled and compared.
- **Rationale**: Matches spec 130's split between headless reference-mirror tests and visual shader
  acceptance, and gives each SC at least one numeric or scripted check before the visual walkthrough.
- **Alternatives considered**: a GPU render test in CI (rejected: the project has no GPU headless
  harness; spec 130 accepted the same split).
