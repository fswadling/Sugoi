# Research — Simplify shader programs

Phase 0 decisions for spec 132. Each decision resolves one design question the specification
leaves to planning; the spec's clarifications (one shared library with typed actor/static
programs; face lighting and outlines always on; only Standard ↔ Grass convertible; one definition
per RGBA channel) are inputs, not open questions.

## D1. Closed program model replaces composable compositions

- **Decision**: Replace `Composition { Lighting; Surface : Expression }`,
  `Lighting = Pbr | Cel`, `Expression = Imported | WindowFade | Texture | Layered`,
  `LayeredSurface` (four texture options + `ChannelDeclaration array` + implicit Blend) and
  `ActorSettings` with closed program types in `core/Surface.fs`:

  ```text
  GroundBase      = ImportedBase | ProjectBase of LayeredTexture
  ChannelDefinition = Unused | Blend of Name : string * Texture : LayeredTexture option
                    | Independent of Name : string
  [<Struct>] GroundChannels =
                    { Red : ChannelDefinition      // all four always present, in fixed order
                      Green : ChannelDefinition
                      Blue : ChannelDefinition
                      Alpha : ChannelDefinition }
  Ground          = { Base : GroundBase
                      Channels : GroundChannels
                      PrimaryName : string
                      ExtraMaps : ExtraMap array
                      Roughness : ScalarBinding option
                      Metallic : ScalarBinding option }
  StaticProgram   = Standard of Ground
                  | Window of Inside : Vector3
                  | Grass of Ground * Grass.GrassEffect
  ActorProgram    = AnimeActor
  Program         = Static of StaticProgram | Actor of ActorProgram
  ShaderDefinition = { Name : string; Program : Program }
  ```

- **Rationale**: FR-001 requires the authored model itself to make nested programs, independent
  lighting, static cel variants, outline modifiers and cross-program settings impossible to
  construct. A closed union with per-case payloads does that structurally; validation only has to
  check values inside one program, never whether a combination is legal. The `GroundChannels`
  record applies the same reasoning to the four RGBA channels (see D3).
- **Alternatives considered**: keep `Composition` and restrict combinations in the editor
  (rejected: the spec demands the model prevent them; persistence could still express them);
  keep `Expression` with only `Imported`/`Texture`/`Layered` (rejected: retains the nesting and the
  lighting axis the spec retires).

## D2. Typed static and actor references, assignments and library

- **Decision**: One `ShaderLibrary = Map<string, ShaderDefinition>` holds both families. Add
  `[<Struct>] StaticShaderReference = StaticShaderReference of string` and
  `[<Struct>] ActorShaderReference = ActorShaderReference of string`.
  `StaticAssignment = { Shader : StaticShaderReference option; Overrides : ParameterOverrides }`
  (with `Overrides.Inside` valid only against a resolved `Window`), and
  `ActorAssignment = { Shader : ActorShaderReference option }`. Static targets (layer settings,
  part/prop/slot assignments) use `StaticAssignment`; actor state and the project actor default use
  `ActorShaderReference option`. Resolution is family-specific (`resolveStatic…` /
  `resolveActor…`) and fails with a diagnostic when a name exists but belongs to the other family
  ("definition 'X' is an anime actor program; static assignments require Standard, Window or
  Grass", and the mirror for actor targets). External names are validated into the typed reference
  when the manifest is decoded.
- **Rationale**: FR-003 and SC-001 require substituting an actor reference for a static one (or
  vice versa) to be rejected by the type system while keeping one shared library and the existing
  inheritance chain (layer → part → slot, nearest explicit selection, window override scope).
- **Alternatives considered**: two separate libraries split by family (rejected by the spec's
  clarification: one shared library); plain `string option` with runtime-only checks (rejected:
  SC-001 asks for a type-level rejection).

## D3. Primary map — one explicit definition per RGBA channel, in a fixed record

- **Decision**: `Ground.Channels` is a fixed record `[<Struct>] GroundChannels = { Red; Green;
  Blue; Alpha : ChannelDefinition }`, following `SplatMap.ChannelRoles`. Each definition is
  `Unused`, `Blend (Name, Texture option)` or `Independent Name`. Because the record has exactly
  four named fields, a missing, duplicated or reordered channel cannot be constructed at all — no
  validator, array length or ordering rule is needed in F#. Validation is limited to the values
  that can still be wrong: blank or symbolically-unsafe active names, duplicate active names, a
  texture on a non-Blend channel, and a texture resource absent from the project texture library.
  The implicit-Blend rule (`effectiveDeclarations` inventing declarations from `Red…Alpha texture
  options`) is removed. The bundled project's formerly implicit "Worn earth" texture channel
  becomes `Blue = Blend "Blue" (Some "Worn earth" tile 2)`.
- **Rationale**: FR-009's single definition per channel removes two sources of truth (separate
  texture fields and declarations) and the rule that a texture implies a Blend declaration. A
  record makes the "four channels exactly once" requirement a property of the type rather than a
  validation pass, which is what FR-001 asks of the authored model.
- **Alternatives considered**: a four-entry array of `{ Channel; Definition }` (rejected: it
  admits missing, duplicate and misordered entries, and then needs a validator to reject them);
  four `ChannelDefinition option` fields on `Ground` (rejected: still admits `None` in four
  places and leaves the defaulting question open); add a third `ChannelRole.Unused` to `SplatMap`
  (rejected: touches map storage, codec and validation for no runtime effect — see D10); keep
  `Red/Green/Blue/Alpha` options beside declarations (rejected: retains the implicit duplication).

## D4. Shared ground material for Standard and Grass

- **Decision**: `Standard` and `Grass` carry the same `Ground` value; only `Grass` adds a
  `Grass.GrassEffect`. Conversion between them moves the `Ground` across unchanged:
  `Standard ground → Grass (ground, Grass.defaultEffect)` and
  `Grass (ground, _) → Standard ground` (grass settings discarded, per FR-008). All ground editing
  (base, channel definitions, textures, roughness/metallic mappings) is one implementation shared
  by both programs.
- **Rationale**: FR-004, FR-006, FR-008 ("Standard and Grass MUST share the same ground and
  painting capabilities"; removal discards only grass-specific settings).
- **Alternatives considered**: a separate grass ground record (rejected: duplicated settings and a
  lossy conversion); keeping grass nested inside a layered ground (rejected: that is the old
  nested-composition shape FR-001 retires).

## D5. Window owns fade and inside direction only

- **Decision**: `Window of Inside : Vector3` carries no ground material. Blend submeshes resolve
  to the retained `StaticWindowPbr` technique (fading glass with the definition's inside direction
  and per-assignment override), with a `Gltf.Blend` submesh whose bounds are invalid staying on
  `StaticWindowPbr` with the fade suppressed (`Data0.W = 0`), as today; every other submesh of the
  same mesh resolves to `StaticPbr` (ordinary imported rendering). `Texture` and `Layered` window combinations — already refused by
  spec 13 validation ("a window fade cannot wrap a texture/layered surface") — no longer exist in
  the model. `ParameterOverrides.Inside` remains valid only when the resolved definition is a
  `Window`; an override against a Standard/Grass definition is refused with the offending
  assignment named. `Surface.flipComposition`/`flipOverride` become Window-only helpers.
- **Rationale**: FR-005 ("Window MUST own the existing fading glass behaviour and inside
  direction… Other submeshes retain ordinary imported rendering"), and the bundled project's
  `SchoolGlass` is `WindowFade Imported (0,0,-1)` over glass and opaque frames.
- **Alternatives considered**: give Window a full `Ground` payload (rejected: FR-005 says the
  other submeshes keep ordinary imported rendering); keep the expression wrapper for windows
  (rejected: keeps the nesting FR-001 removes).

## D6. AnimeActor has no settings and one rendering path

- **Decision**: `ActorProgram = AnimeActor` carries no fields. `Surface.ActorSettings`,
  `isActorEligible`, `ShaderLibrary.actorSettingsFor`/`actorSettingsOf`,
  `Selection.setActorSettings`, the `SetActorSettings`-style command, the Shader panel's
  "Face lighting"/"Outlines" checkboxes and `ActorSettingsDto` are removed. Actor definitions
  always submit the cel body pass plus the outline pass with face-region lighting enabled; actor
  assignments and the default actor selection accept only `AnimeActor` definitions.
- **Rationale**: FR-007 and SC-001/SC-007 ("Neither the editor nor the manifest may expose a
  switch for face lighting or outlines").
- **Alternatives considered**: keep the toggles as hidden constants (rejected: dead authoring
  state and DTO fields); move the toggles to per-assignment overrides (rejected: the spec retires
  them entirely).

## D7. Static cel rendering and cel grass are deleted, not retained dormant

- **Decision**: Remove `shaders/static-cel.frag`, `texture-cel.frag`, `layered-cel.frag`,
  `window-cel.frag`, `grass-cel.frag` and their `.spv` binaries, together with the
  `StaticCel`, `StaticWindowCel`, `StaticTextureCel`, `StaticLayeredCel` and `GrassCel` pipelines
  and techniques. `Surface.Technique` becomes `StaticPbr | StaticWindowPbr | StaticTexturePbr |
  StaticLayeredPbr | StaticDiagnostic | ActorCel | ActorOutline` (existing names kept to limit
  churn). `common/cel.glsl` and `cel.frag` stay for the actor body. `GrassShading` loses
  `BandLow`, `BandHigh`, `BandSoftness` (and their validation/ordering rules);
  `Grass.celBand` and `common/grass.glsl`'s `grassCelBand` are removed; `grass-pbr.frag` is the
  only grass fragment stage.
- **Rationale**: FR-006 ("Remove the cel grass variant and its band controls"), FR-015 ("Remove
  obsolete composition and unused variant selection paths") and the spec's assumption that static
  cel rendering is retired.
- **Alternatives considered**: leave the cel pipelines compiled but unreachable (rejected:
  FR-015); keep the grass band settings as inert fields (rejected: FR-006 removes them and
  FR-001 forbids settings from unrelated programs).

## D8. Evaluate grass scalars at the blade root

The binding descriptors belong in the vertex stage because every vertex has the blade’s
original root UV. Evaluate the scalar controls there and pass the four values needed by the
fragment stage in one flat vector. Keep the directional and view-dependent lighting equations
in the fragment stage. This avoids sampling a moving blade’s projected position or looking up
every control map per fragment. Use the 624-byte vertex and 64-byte fragment layout in the
rendering contract. Preserve existing layered material slots. Test the CPU packing against GLSL
including the no-paint case, and measure the cost on the reference route.

## D9. Manifest format 14 with direct program encoding, no migration loader

- **Decision**: `projectVersion = 14`. DTOs:

  ```text
  ShaderDefinitionDto = { Name : string; Program : ProgramDto }
  ProgramDto = Standard of GroundDto
             | Window of Vec3Dto
             | Grass of GroundDto * GrassDto
             | AnimeActor
  GroundDto  = { Base : GroundBaseDto
                 PrimaryName : string
                 ExtraMaps : ExtraMapDto array
                 Channels : GroundChannelsDto
                 Roughness : ScalarBindingDto option
                 Metallic : ScalarBindingDto option }
  GroundChannelsDto = { Red : ChannelDefinitionDto
                        Green : ChannelDefinitionDto
                        Blue : ChannelDefinitionDto
                        Alpha : ChannelDefinitionDto }
  ChannelDefinitionDto = Unused
                       | Blend of Name : string * Texture : LayeredTextureDto option
                       | Independent of Name : string
  ```

  `GrassDto` keeps the field names except for the three removed band fields. All 21 numeric controls use GrassBindingDto (D16).
  `GroundBaseDto = ImportedBase | ProjectBase of LayeredTextureDto`. Assignments
  (`Shader : string option`), actor assignments and `DefaultActorShader` keep plain names in the
  DTO and are turned into typed references at decode, where the name is checked against the
  target family. Only format 14 is accepted; 13 and older fail with the existing
  "unsupported version N (expected 14)" message and are never reinterpreted as Standard. A
  malformed/unknown program token, a setting belonging to another program, or a channel definition
  violating D3 is refused naming the definition and setting via the existing raw-symbol and
  decode-context path. The bundled project is generated from the converted in-memory library and
  re-encoded, so formatting matches the codec.
- **Rationale**: FR-014 ("Save definitions directly as named program choices"), FR-013's diagnosis
  requirements, and the assumption that no general migration tool is maintained.
- **Alternatives considered**: migrate format 13 compositions to programs in the loader
  (rejected by assumption; the composition-to-program mapping would also have to invent answers
  for cel/layered windows); bump the format without renaming the DTOs (rejected: the DTO would
  still express the retired combinations).

## D10. Primary map roles and budget

- **Decision**: Keep `SplatMap.ChannelRoles` (`Blend | Independent`), the 4-byte-per-texel RGBA8
  maps, the payload codec, `PaintRoles` compatibility rules and the 100 % Blend budget. The
  authored channel definition and the effective paint-map role are distinct: a definition
  contributes `Blend → Blend`, `Independent → Independent`, and `Unused → no declaration`. A
  channel no slot declares therefore keeps the map's retained (possibly dormant) role, or `Blend`
  when the target has no paint — exactly what `PaintRoles.targetRoleVector` does today. `Unused`
  can never conflict with another slot's declaration and never changes dormant paint.
  `PaintRoles.consumersOf` derives consumers and labels from the resolved ground's active channel
  definitions plus `Roughness`/`Metallic` bindings and the `GrassEffect` bindings. A role change
  between definitions still requires the existing budget proof and dormant-sample rules, and no
  program edit or conversion may rewrite map bytes.
- **Rationale**: FR-009, FR-010, FR-011. Mapping `Unused → Independent` would be a behavioural
  regression: two slots sharing a map with `Blend` on one and `Unused` on the other would report a
  role conflict, and a dormant Blend channel would silently flip to Independent.
- **Alternatives considered**: map `Unused → Independent` everywhere (rejected: breaks the shared
  `Blend`/`Unused` slot case and dormant-paint behaviour); remove the unused channel from the role
  vector by forcing `Blend` (rejected: wrong for a map that retained `Independent`).

## D11. Editorial flow: program choice, per-program editors, one conversion

- **Decision**: The Shaders panel's create row gains a program choice (Standard, Window, Grass,
  AnimeActor) and creates the definition with that program's defaults. The editor below the list
  renders only the selected program's sections: Standard — base (imported or project texture),
  the map controls from D15, the four primary channel definitions (`Unused` / `Blend` with optional texture / `Independent` with
  name), roughness/metallic bindings; Window — inside direction; Grass — the Standard ground
  editor plus the existing grass rows (grass effect, colour contrast groups, reset, enable and
  remove-grass); AnimeActor — a read-only note, no controls. Add grass / Remove grass are
  explicit Standard ↔ Grass conversion actions (one undo step, definition identity kept). Static
  assignment pickers (Inspector, layers, parts, props, slots) list Standard/Window/Grass
  definitions only; actor assignment and actor-default pickers list AnimeActor definitions only;
  the inside-direction override row appears only when the resolved definition is a Window. All
  commits go through the existing single `SetShaderLibrary` step with live preview on drag and
  acceptance on release; unchanged values are no-ops.
- **Rationale**: FR-002, FR-008, FR-012 and SC-001/SC-003.
- **Alternatives considered**: one tree of editors with disabled controls per program (rejected:
  exactly the "discover by trial and error" the spec removes); convert through delete/recreate
  (rejected: loses identity and references).

## D12. Technique selection: alpha modes, constant bindings, on-PBR diagnostics

- **Decision**: `SurfaceResolver` selects only the retained PBR techniques using the existing
  rules:
  - glTF alpha mode (`Opaque` / `Mask` / `Blend`) is evaluated independently of a `Blend` channel
    definition. An imported `Gltf.Blend` material resolves to `StaticPbr` and binds `PbrBlend`;
    `Gltf.Mask` resolves to `StaticPbr` on `PbrOpaque` with the existing alpha-test uniform. Only
    project-texture and layered grounds are refused on non-opaque submeshes
    (`StaticDiagnostic`), exactly as today — so a project base requires `Gltf.Opaque`.
  - **The definition selects the technique; the target's paint never does.** A `Standard` ground
    is layered when a `Blend` channel carries a texture or `Roughness`/`Metallic` is `Some`
    (constant or painted), and plain otherwise. A plain ground resolves to
    `StaticPbr`/`StaticTexturePbr` whatever is painted on its maps and binds no paint array, so
    dormant samples are ignored; an extra map can reach the layered path only through a painted
    roughness/metallic binding. Precedence is selection validity, then program and geometry, then
    ground kind, then consumed-map damage.
  - **Only consumed maps can force a diagnostic.** A layered draw consumes Primary plus the source
    map of every painted scalar or grass binding. Grass bindings consume only while the effect is
    enabled: a disabled `Grass.Enabled` keeps validation, retained paint and removal guards but
    allocates no grass-only layer and cannot diagnose. Damage to a dormant map, or to any map on a
    plain ground, renders normally and stays recoverable from the paint panel.
  - **Any** active roughness/metallic binding — constant or painted — keeps the ground on
    `StaticLayeredPbr`, using the existing zero-coverage binding when no paint map exists
    (`SurfaceResolver.hasActiveParameterBinding` semantics). A `Standard (Imported, all Unused,
    Roughness = Constant 0.2)` definition is therefore layered, not plain PBR.
  - `StaticDiagnostic` moves from the deleted cel pipeline onto the PBR static shader.
    `SurfaceBinding.samplerCount` becomes 4 for `StaticDiagnostic`, `staticPipeline` returns
    `pipelines.PbrOpaque`, and the diagnostic material continues to zero `HasAlbedo`/`HasNormal`/
    `HasMetallicRoughness`/`HasEmissive` so nothing is sampled. Actors keep their skinned
    diagnostic (`ActorRender` diagnostic appearance → `ActorCel` with diagnostic light and
    material); missing actor shaders never resolve to `StaticDiagnostic`.
- **Rationale**: the user-facing rules (FR-004, FR-005, FR-006, FR-013) are unchanged behaviour;
  only the pipeline set shrinks. Keeping constant bindings on the layered path is required because
  `static.frag` has no roughness/metallic uniform, and moving diagnostics to PBR is forced by
  removing the cel pipelines.
- **Alternatives considered**: fold `Gltf.Blend` into the layered path (rejected: renders ordinary
  transparent imported materials opaque and conflates alpha mode with the splat `Blend` role);
  drop the diagnostic to `StaticPbr` without changing sampler counts (rejected: the sampler count
  and pipeline layout must agree at bind time); move diagnostics to a new diagnostic shader
  (rejected: FR-015 forbids new passes and the PBR path already renders a flat base colour).

## D13. The unused `requiredPrograms` projection is deleted

- **Decision**: Delete `ShaderLibrary.requiredPrograms`, `requiredTechniquesForDefinition` and
  `techniquesForComposition` (and their `test/ShaderLibraryTests.fs` / `test/CelTests.fs`
  assertions). The retained technique set is described once, by `Surface.Technique` and the
  renderer's pipeline switch.
- **Rationale**: the projection has no production caller — only tests. Retaining it would keep a
  second description of the renderer's supported techniques alive for the shader compiler this
  feature abandons (FR-015, Minimalism I).
- **Alternatives considered**: keep it updated over the retained techniques (rejected: a
  maintained duplicate description with no consumer); keep it dormant behind a comment (rejected:
  FR-015 requires unused variant paths to be removed).

## D14. Test and acceptance strategy

- **Decision**: Headless tests become program tests:
  `test/SurfaceTests.fs` (program/ground/channel-definition validation, technique mapping, name
  rules), `test/ShaderLibraryTests.fs` (typed resolution, family rejections, Standard ↔ Grass
  conversion invariants, program-preserving edits, rename/duplicate/delete),
  `test/EnvironmentLayerTests.fs` (technique selection: imported opaque/masked/blend, project
  base, layered, constant and painted bindings, grass, window override, diagnostics),
  `test/ProjectTests.fs` (format 14 round-trip, refusal of format 13, unknown program token,
  wrong-family reference, cross-program setting, missing/duplicate channel key),
  `test/SelectionTests.fs` (one-undo-step edits and conversions, rejected edits leaving
  library/history/paint unchanged), `test/ShaderPanelTests.fs` (native frames over the
  per-program editors with no toggles, idle inertness), `test/GrassTests.fs` /
  `test/GrassIntegrationTests.fs` (all 21 scalars with their ranges, `OriginalMaterial` absent,
  root evaluation against the CPU mirror, feasible-coverage ordering, validation without band
  fields, format 14 round-trip, conversion preserves paint), `test/GrassBatchTests.fs` /
  `test/EnvironmentBatchTests.fs` (624/64-byte uniforms, descriptor offsets, lighting-only paint,
  painted slope, 24-layer inputs), `test/PaintRolesTests.fs` / `test/PaintPersistenceTests.fs` /
  `test/TexturePanelTests.fs` / `test/McpTests.fs` (channel definitions, roles, budgets, dormant
  paint, `Unused` never declaring a role, typed references). Regression cases kept explicitly:
  missing static shader diagnostic (PBR path), missing actor shader diagnostic (skinned path),
  damaged consumed map forcing the diagnostic and a damaged dormant map rendering normally, and a
  shared map with `Blend` on one slot and `Unused` on another. Cel-specific
  tests, actor-toggle tests, conversion-notice tests and `requiredPrograms` tests are deleted.
  Visual acceptance (program appearance, window fade both sides, opaque frames, actor face lighting
  and silhouettes, grass look and wind) and the SC-006 benchmark use `quickstart.md` with the
  converted bundled project compared against pre-change captures.
- **Decision**: Foundation work is behaviour-preserving migration: the four-program model, library,
  resolution, paint roles, typed references, rendering and format 14 land together with the
  mechanical rewrite of every module that references the removed types, so the solution and tests
  build and pass at the end of the foundational phase (see the restructured `tasks.md`). User
  stories retain only behavioural additions, editor work and acceptance.
- **Rationale**: SC-001…SC-005, SC-007, SC-008 and SC-009 include headless checks; appearance and performance need
  the reference machine as in specs 129/131. A foundational phase that cannot compile would make
  every intermediate checkpoint unverifiable.
- **Alternatives considered**: keep composition tests behind an adapter (rejected: the composition
  model no longer exists); land the model first and accept a non-building solution until the last
  editor task (rejected: no checkpoint could be validated).

## D15. Named maps for painted inputs (FR-009–011, FR-016–018, SC-008)

A shader definition names one primary map and zero or more independent RGBA maps. The latter
use four optional names so textures and Blend cannot be expressed there. One Blend budget keeps
the existing stroke arithmetic, ground colour and four texture layers intact. Supporting texture
layers on additional maps would require cross-map normalisation and undo, which are deferred.

Use Primary and persistent extra IDs in both scalar and grass sources. Names and ordered list
positions change during editing. Using either as identity could silently redirect saved paint.
Keep sparse references per target, including dormant entries, with the existing blob encoding.
The same ID on another placement has independent samples. A definition copy retains its IDs so
reassignment to the copy can reuse existing paint.

Project active sources to compact GPU array layers when resolving a draw. All maps share the
target layout, so the array uses one UV and the existing sampler slot. A draw needs at most
the primary and 23 different variable sources (two material and 21 grass). This bounds
the working set without limiting how many maps authors can declare. Extra 1024² RGBA8 layers
cost 4 MiB each before mipmaps. Measure the multi-map case separately from the baseline.
See the rendering contract for zero coverage, lookup and invalidation rules.

## D16. Shared scalar bindings (FR-019–021, SC-009)

Use a single scalar union parameterised by its zero endpoint. Numeric grass values can share
editor and validation code with one another. Ground properties retain their OriginalMaterial
option without exposing it on grass. A program explicitly lists its supported parameters.
No shader graph, arbitrary expression evaluation or runtime compiler is required.

Maximum slope is already evaluated at draw time from the transformed normal. Painting its
degree limit can keep the existing candidate lattice. Clump controls and normal shaping use
the root sample before lighting. RGB colours, switches and scene inputs keep their own types.
Preserve the current appearance by wrapping prior numeric constants on conversion.

Validate the root shade ordering over feasible coverage pairs (data-model §3). Testing only
the current image would allow a future stroke to break an accepted definition. Comparing
independent extremes for linked channels would reject valid coordinated gradients.
