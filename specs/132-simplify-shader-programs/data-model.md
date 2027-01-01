# Data Model — Simplify shader programs

This feature replaces the composable surface model (`Composition`, `Lighting`, `Expression`,
`LayeredSurface`, `ActorSettings`) with four explicit programs, one shared library and typed
static/actor references, and moves `project.manifest` to format 14. Bindings gain map identities. Each paint payload retains its existing encoding and the school scene keeps its samples.

See [D1–D16 in research.md](research.md) for the decisions behind this model and
[contracts/authoring.md](contracts/authoring.md) / [contracts/rendering.md](contracts/rendering.md)
for the persistence and rendering contracts.

## 1. Programs

```text
Program          = Static of StaticProgram | Actor of ActorProgram
StaticProgram    = Standard of Ground
                 | Window of Inside : Vector3
                 | Grass of Ground * Grass.GrassEffect
ActorProgram     = AnimeActor
```

| Program | Settings | Targets | Rendering |
| --- | --- | --- | --- |
| `Standard` | `Ground` (base, four channels per map, optional roughness/metallic mappings) | static geometry: layers, environment parts, props, material slots | imported PBR / tiled project-texture PBR / layered PBR |
| `Window` | `Inside : Vector3` | static geometry; only Blend submeshes fade | fading window pass on Blend submeshes, ordinary imported rendering elsewhere |
| `Grass` | `Ground` + `Grass.GrassEffect` | static geometry, opaque submeshes only | Standard's ground plus the grass pass |
| `AnimeActor` | none | actors, the project actor default | skinned cel body with face-region lighting plus outline pass, always |

There is no `Lighting` selector, no `Expression` tree, no `ActorSettings` and no per-program
attribute on a definition other than its `Program` value. Static cel rendering and the cel grass
variant do not exist.

## 2. Ground material (shared by Standard and Grass)

```text
GroundBase        = ImportedBase | ProjectBase of LayeredTexture
LayeredTexture    = { Resource : string; TileMetres : float32 }
ChannelDefinition = Unused
                  | Blend of Name : string * Texture : LayeredTexture option
                  | Independent of Name : string
[<Struct>] GroundChannels =
                    { Red : ChannelDefinition
                      Green : ChannelDefinition
                      Blue : ChannelDefinition
                      Alpha : ChannelDefinition }
PaintMapId        = Primary | Extra of System.Guid
PaintSource       = { Map : PaintMapId; Channel : PaintChannel }
ScalarBinding<'Zero> = Constant of float32 | Painted of PaintSource * Zero:'Zero * Full:float32
ExtraChannels     = { Red : string option; Green : string option
                      Blue : string option; Alpha : string option }
ExtraMap          = { Id : System.Guid; Name : string; Channels : ExtraChannels }
Ground            = { Base : GroundBase
                      PrimaryName : string
                      ExtraMaps : ExtraMap array
                      Channels : GroundChannels
                      Roughness : Surface.ScalarBinding option
                      Metallic : Surface.ScalarBinding option }
```

- `GroundChannels` is a fixed record, following `SplatMap.ChannelRoles`: all four channels always
  exist in a fixed order, so a missing, duplicated or reordered channel cannot be constructed.
  `Surface.channelDefinition channels channel` selects one; there is no implicit-Blend rule.
- A `Blend` channel may carry a project texture (`LayeredTexture`); `Unused` and `Independent`
  channels carry no texture. The texture belongs to the channel definition.
- `Roughness` / `Metallic` use the alias `Surface.ScalarBinding = SplatMap.ScalarBinding<ScalarEndpoint>`: `Constant of float32` or
  `Painted of PaintSource * ScalarEndpoint * float32` where
  `ScalarEndpoint = Explicit of float32 | OriginalMaterial`. A painted mapping names a map and may
  reference any `Blend` or `Independent` channel on that map (never `Unused`, never an absent extra
  lane); on an extra map every named channel is `Independent`.
- **The authored definition is not the effective paint-map role.** A definition contributes:
  `Blend → SplatMap.ChannelRole.Blend`, `Independent → SplatMap.ChannelRole.Independent`, and
  `Unused → no declaration`. This keeps `PaintRoles.targetRoleVector` semantics: a channel no
  definition declares keeps the map's retained (possibly dormant) role, or `Blend` for an unpainted primary channel. `Unused` therefore never conflicts with another slot's declaration for the same
  channel and never changes dormant paint — two slots sharing a map may hold `Blend` and `Unused`
  on the same channel without a role conflict.
- On the GPU, `Unused` is still excluded from sampling and blending: `uLayerTile[c].y = 0` (no
  texture) and `uChannelRole[c] = 1`, which gives it zero weight in `splatWeights`. That is a
  renderer detail, not a paint-role declaration.

### Map ownership and lookup

Define `PaintMapId`, `PaintSource`, `ExtraMap`, `ExtraChannels` and the sparse target paint set
(`PaintSet`, an ordered map keyed by `PaintMapId`) in `core/SplatMap.fs`, which already compiles
before `core/Grass.fs` and `core/Surface.fs`, so bindings, the ground model and the codec share one
definition with no compile-order change. The specification's "additional maps" are `ExtraMaps` in
the model and `ExtraMapDto` in the manifest. Primary has a fixed identity and defaults to the name
Ground. ExtraMaps is ordered for display.
Each extra channel is either None (unused) or Some active name. This type cannot carry a texture
or Blend role. Store all four physical roles as Independent on extra maps, even for unused lanes.
Map names are trimmed, nonblank, symbolically safe and unique within a definition. Channel names
are unique within each map. Fresh extras get unique nonempty IDs. Copy IDs on definition duplication.

Replace each prop and part's optional paint with a `PaintSet` keyed by `PaintMapId`. A missing
entry reads zero. Allocate on first effective stroke, including when Primary has no data.
Retain the existing footprint, local projection and resolution across all entries, including dormant
entries. Merge slot declarations by map ID and channel. Equal IDs on one target share paint, even
if labels differ. Distinct IDs with equal labels remain separate. Display slot context to resolve
ambiguity. Removing a declaration keeps its data dormant. Validate every binding against its own
definition, including disabled grass. Keep only the primary map in texture budget proofs.

## 3. Grass effect

Define the shared scalar union in core/SplatMap.fs. The zero endpoint type allows OriginalMaterial
only for ground properties. Grass uses numeric endpoints. Every field in the following groups
marked GrassBinding accepts either mode. Groups abbreviate individual named fields.

```text
GrassBinding = SplatMap.ScalarBinding<float32>
GrassEffect = { Enabled : bool
                Density, Height, Width, Curvature, Variation, WindResponse, MaxSlopeDegrees : GrassBinding
                ColourMode : Surface | Tinted | Custom
                Tint : Vector3; Custom : Vector3
                Contrast : GrassContrast }
GrassContrast = { ClumpBrightness, ClumpContrast, ColourGrouping, ColourPatchScale : GrassBinding
                  WarmTint : Vector3; Shading : GrassShading }
GrassShading  = { RootShadeSparse, RootShadeDense, TipLighten, Transmission, LeafGain,
                  PerBladeLean, CurvatureLean, ClumpLean, DiffuseFloor, SlopeBias : GrassBinding }
```

Preserve the six existing binding ranges. MaxSlopeDegrees is 0..90, ClumpBrightness 0.5..1.25,
ClumpContrast 0..0.75, ColourGrouping 0..1 and ColourPatchScale 0.02..1. Defaults are constants.
Validate constants and both endpoints even if the source has no painted samples.

Removed from `GrassShading`: `BandLow`, `BandHigh`, `BandSoftness` (and with them the
`BandLow < BandHigh` and `softness < half band spacing` ordering rules and
`bandSoftnessMinimum`/`bandSoftnessMaximum`). Remaining validation: all values finite and in range
(`RootShadeSparse/Dense 0.01..1`, `TipLighten 1.01..3`, `Transmission 0..2`, `LeafGain 0.01..8`,
`PerBladeLean 0..0.5`, `CurvatureLean/ClumpLean 0..2`, `DiffuseFloor 0..0.95`, `SlopeBias 0..8`),
and `RootShadeSparse > RootShadeDense`, `TipLighten > RootShadeSparse`. Grass keeps the spec 131
colour-contrast formula (`vClump = brightness + contrast * (field - 0.5)`) and the PBR
ground-normalised sun term (÷ π).

### Ordering across coverage

For each strict inequality evaluate both sides at the vertices of the feasible coverage domain.
A constant has one value. For the same map ID and channel compare matching endpoints (0,0)
and (1,1). For different primary Blend channels check (0,0), (1,0), (0,1) because their sum
cannot exceed one. For distinct independent sources or a mixed pair also check (1,1).
These tests cover increasing and decreasing bindings because the difference is affine.
A missing paint asset gives zero coverage, never an exemption from validation. Check all
sources against Ground even when disabled. Consumer lists and removal guards include all 21
bindings. CPU evaluators use a root's map-qualified coverage and preserve existing equations.

## 4. Library, references and assignments

```text
ShaderDefinition = { Name : string; Program : Program }
ShaderLibrary    = Map<string, ShaderDefinition>          // ordered by trimmed case-sensitive name

[<Struct>] StaticShaderReference = StaticShaderReference of string
[<Struct>] ActorShaderReference  = ActorShaderReference of string

[<Struct>] ParameterOverrides = { Inside : Vector3 option }
[<Struct>] StaticAssignment   = { Shader : StaticShaderReference option; Overrides : ParameterOverrides }
[<Struct>] ActorAssignment    = { Shader : ActorShaderReference option }

Assignments    = { Whole : StaticAssignment option; Slots : SlotAssignment array }
SlotAssignment = { MaterialIndex : int; Assignment : StaticAssignment }
PartSurface    = { Name : string; SubmeshIndex : int; SubmeshCount : int; Assignments : Assignments }
```

- Static targets: `EnvironmentLayer.Settings.Shader`, `PropState.Surfaces` (whole/slot),
  `PartSurface.Assignments`. Actor targets: `ActorState.Shader` and
  `GameplayState.DefaultActorShader` (`ActorShaderReference option`).
- Resolution is per family: a static reference resolves only to a `Standard`, `Window` or `Grass`
  definition; an actor reference only to an `AnimeActor` definition. A name that exists in the
  other family fails with a diagnostic naming the definition and the target family.
- Inheritance is unchanged: layer → part → prop/slot, nearest explicit selection wins, a missing
  selection at an eligible scope inherits, a required scope without a selection is an error, and a
  missing/unresolvable selection resolves to `StaticDiagnostic` with the existing diagnostics.
- `Overrides.Inside` is honoured only when the resolved definition is a `Window`; an inside
  override on a resolved Standard/Grass definition is refused when the change is validated and
  when the project is loaded.

## 5. Techniques

`Surface.Technique` shrinks to the retained programs:

| Technique | Program / submesh | Shader pair |
| --- | --- | --- |
| `StaticPbr` | Standard imported base, plain ground, any alpha mode; Window on any non-`Gltf.Blend` submesh | `static.vert` + `static.frag` |
| `StaticTexturePbr` | Standard project base, plain ground, `Gltf.Opaque` only | `texture.vert` + `texture-pbr.frag` |
| `StaticLayeredPbr` | Standard layered ground or Grass, `Gltf.Opaque` (Grass is always layered) | `layered.vert` + `layered-pbr.frag` |
| `StaticWindowPbr` | Window on `Gltf.Blend` submeshes; invalid bounds suppress the fade (`Data0.W = 0`) | `window.vert` + `window.frag` |
| `StaticDiagnostic` | engine-owned missing/damaged static presentation, damaged selection, a damaged map the draw consumes, Grass on a non-opaque submesh, and a project-texture or layered ground on `Gltf.Mask`/`Gltf.Blend` | `static.vert` + `static.frag` on the PBR pipeline |
| `ActorCel` | AnimeActor body and face, including the skinned diagnostic appearance | `mesh.vert` + `cel.frag` |
| `ActorOutline` | AnimeActor outline pass | `mesh.vert` + `outline.frag` |

- **Ground kind selects the technique; target paint does not.** A ground is **layered** when a
  `Blend` channel carries a texture or `Roughness`/`Metallic` is `Some` (constant or painted), and
  **plain** otherwise. A layered ground uses `StaticLayeredPbr` on opaque submeshes, with a
  constant binding using the existing zero-coverage binding while no paint map exists. A plain
  ground resolves to `StaticPbr` or `StaticTexturePbr` whatever is painted on its maps, and binds
  no paint array, so those samples stay dormant. An extra map cannot make a ground layered on its
  own: it carries no texture, and its only route to the technique is a painted
  roughness/metallic binding.
- **Project-texture and layered grounds require `Gltf.Opaque`.** On `Gltf.Mask` or `Gltf.Blend`
  submeshes they resolve to `StaticDiagnostic` (existing rule); an imported base accepts every
  alpha mode.
- **Only consumed maps can force a diagnostic.** A layered draw consumes Primary plus the source
  map of every painted roughness/metallic/grass binding. Grass bindings count as consumers only
  while the effect is enabled: a disabled `Grass.Enabled` keeps its bindings validated, retains
  its paint and blocks removals, but allocates no grass-only layer and cannot force a diagnostic.
  A damaged consumed map resolves to `StaticDiagnostic`; a damaged dormant map, or a damaged map
  on a plain ground, is ignored by rendering and stays recoverable through the paint panel.
- **Alpha mode and channel role are separate concepts.** `Gltf.Opaque`, `Gltf.Mask` and
  `Gltf.Blend` are material alpha modes; `Blend` in a channel definition is a splat-map layer role
  that shares the 100 % budget. An imported `Gltf.Blend` material stays on `StaticPbr` and selects
  the existing `PbrBlend` pipeline; masking is the existing alpha-test uniform on `PbrOpaque`.
- `StaticDiagnostic` leaves the removed cel pipeline: it now renders with the PBR static shader and
  its four-sampler binding (see `contracts/rendering.md`). Actors keep their own skinned diagnostic
  path (`ActorCel` with the diagnostic material and lighting).
- Removed: `StaticCel`, `StaticWindowCel`, `StaticTextureCel`, `StaticLayeredCel`, `GrassCel`.
  Grass is rendered by the existing separate grass pass over `StaticLayeredPbr` sources; the cel
grass pipeline is deleted.

## 6. Validation rules

**Definition** (reported as `shader definition '<name>': <reason>`):
- Name nonblank, trimmed, symbolically safe (existing `validateName`).
- `Standard`/`Grass` ground: base texture (when `ProjectBase`) names an existing project texture
  and `TileMetres` is finite and in range; primary channel definitions satisfy §2 (active names
  nonblank, unique among the four and symbolically safe, texture only on `Blend`, texture resource
  exists) — channel presence and order need no check because `GroundChannels` is a record.
- Ground maps: `PrimaryName` trimmed, nonblank and symbolically safe; every `ExtraMaps` entry has a
  canonical nonempty GUID, a trimmed nonblank symbolically-safe name unique within the definition
  (including against `PrimaryName`), and four lanes that are each `None` (unused) or `Some name`
  (Independent, nonblank, symbolically safe, unique within that map); no texture or `Blend` is
  representable on an extra.
- Scalar bindings satisfy existing ranges (`Roughness 0.05..1`, `Metallic 0..1`) and endpoints are
  finite/in range; every painted scalar or grass source names a declared map (Primary or an
  `ExtraMaps` entry) and a `Blend` or `Independent` channel on that map (never `Unused`, never an
  absent extra lane); a binding whose map or channel is undeclared is refused.
- `Grass` effect: `Grass.validateEffect` (all 21 bindings, max slope, colour mode/tint/custom,
  contrast, and the remaining shading ranges of §3). Strict inequalities are validated over the
  feasible coverage domain of §3 "Ordering across coverage" — matching endpoints for one source,
  the three Blend vertices for two primary Blend channels, and all four corners for independent
  sources — including disabled grass and absent paint assets; consumer lists and removal guards
  include all 21 bindings.
- `Window`: `Inside` finite and non-zero (existing `validateInside`).
- `AnimeActor`: no additional settings.
- Family: an actor definition never carries ground/grass/window data and vice versa — enforced by
  the types, and by the codec for raw text (§7).

**Assignment** (reported with the assignment's scope, e.g. `scenario '<s>' zone '<z>' part '<p>':
whole assignment: …`):
- Referenced name exists and belongs to the target's family.
- `Overrides.Inside` finite and non-zero; only against a resolved `Window`.
- Mesh/target eligibility as today: `Window` fades only Blend submeshes; layered/grass requires
  opaque static submeshes; actor references only on actors; an imported/project/layered static
  definition is assignable to any static target.
- Channel-role conflicts between the previous and new definition on a shared target are diagnosed
  before the change is accepted (existing budget/dormant rules).
- Map rules for a target: every binding names a map declared by its definition, while a stored
  `PaintSet` entry may name a map the resolved definition no longer declares — removed maps,
  unbound declarations and reassignment to a definition with a different map layout keep their
  samples as dormant data that round-trips. Target map IDs are canonical and unique, all entries
  share the target's footprint, projection and resolution, and extra entries carry no Blend role
  metadata.

## 7. Persisted model — `project.manifest` format 14

```text
ShaderDefinitionDto = { Name : string; Program : ProgramDto }
ProgramDto          = Standard of GroundDto
                    | Window of Vec3Dto
                    | Grass of GroundDto * GrassDto
                    | AnimeActor
GroundDto           = { Base : GroundBaseDto
                        PrimaryName : string
                        ExtraMaps : ExtraMapDto array
                        Channels : GroundChannelsDto
                        Roughness : ScalarBindingDto option
                        Metallic : ScalarBindingDto option }
GroundBaseDto       = ImportedBase | ProjectBase of LayeredTextureDto
[<SymbolicExpansion>] GroundChannelsDto =
                    { Red : ChannelDefinitionDto
                      Green : ChannelDefinitionDto
                      Blue : ChannelDefinitionDto
                      Alpha : ChannelDefinitionDto }
ChannelDefinitionDto = Unused
                     | Blend of Name : string * Texture : LayeredTextureDto option
                     | Independent of Name : string
GrassShadingDto     = { RootShadeSparse; RootShadeDense; TipLighten; Transmission; LeafGain
                        PerBladeLean; CurvatureLean; ClumpLean; DiffuseFloor; SlopeBias }
```

- `GrassDto` keeps its fields (`Enabled`, bindings, `MaxSlopeDegrees`, `ColourMode`, `Tint`,
  `Custom`, `Contrast`) with all 21 scalars encoded as GrassBindingDto, including every field of GrassShadingDto. See the authoring contract.
- Static assignments keep `{ Shader : string option; Overrides : { Inside : Vec3Dto option } }`;
  actor assignments and `DefaultActorShader` keep `string option`. Decode maps static names to
  `StaticShaderReference` and actor names to `ActorShaderReference` after checking the family in
  the library; a wrong-family or missing name is refused with the definition/assignment named.
- `Project.Version = 14`. Only format 14 is accepted; any other version (including 13) is refused
  with `project: unsupported version N (expected 14)` and never reinterpreted as Standard.
- Unknown program tokens, a program carrying another program's field (for example a `Window`
  with `Channels` or a `Standard` with a `Grass` block), a channel definition violating §2, a
  missing, duplicated or unknown channel key in `Channels` (Prime would otherwise default the
  missing channel and ignore the duplicate), or an out-of-range/non-finite number fail decode
  through the raw symbol validator and the decode-context path, naming the definition and the
  field.
- `Channels` encodes as a named record:
  `[Channels [[Red [Independent "Lawn density"]] [Green [Independent "Blade height"]]
  [Blue [Blend "Blue" [Some [[Resource "Worn earth"] [TileMetres 2]]]]] [Alpha Unused]]]`.
- PropDto and PartPaintDto store keyed paint references as specified in the authoring contract. Unrelated DTOs stay unchanged.

## 8. Editing and conversion semantics

- **Create**: the author picks one of the four programs; the definition starts with
  `Standard (Ground { Base = ImportedBase; PrimaryName = "Ground"; ExtraMaps = [||]; Channels = allUnusedChannels; Roughness = None;
  Metallic = None })`, `Window { Inside = (0, 0, -1) }`, `Grass (defaultGround,
  Grass.defaultEffect)` or `AnimeActor`.
- **Edit**: a definition keeps its program; each program's settings are edited by its own editor
  section. Every committed edit is one `SetShaderLibrary` undo step with live preview while
  dragging; an unchanged value creates no history entry and no project write.
- **Convert**: `Standard ground → Grass (ground, Grass.defaultEffect)` and
  `Grass (ground, _) → Standard ground`. Conversion keeps the definition name, ground, channel
  definitions, mappings and paint; it is one undo step; the reverse conversion restores the exact
  previous `Grass` value through undo. No other program change is offered; changing to Window or
  AnimeActor requires creating a separate definition and reassigning.
- **Disable** (`Grass.Enabled = false`) retains all grass settings and is not a conversion.
- **Duplicate/rename/delete**: duplication copies the definition's program; rename rewrites live
  and registered references (static references where the definition is static, actor references
  and the actor default where it is an actor definition); deletion in use stays refused.
- **Undo/redo**: `SetShaderLibrary` (and rename) payloads carry whole libraries, so undo restores
  the previous program, references and paint unchanged; conversions are a single library step.
- **Preview**: previews install a draft library on the live zones (existing mechanism); cancel
  restores the committed library; no preview writes history or the manifest.

## 9. Bundled project conversion

The bundled `project.manifest` is converted once, in memory, and rewritten at format 14:

| Definition | Format 13 | Format 14 |
| --- | --- | --- |
| `Standard` | `Pbr` + `Imported` | `Standard (ImportedBase, four Unused channels, no bindings)` |
| `Grass` | `Pbr` + layered (`ImportedBase`; textures only on Blue = "Worn earth" tile 2; declarations Red Independent "Lawn density", Green Independent "Blade height"; `Roughness Some (Constant 1)`; `Metallic None`; grass effect and contrast) | `Grass (Ground { Base = ImportedBase; Channels = { Red = Independent "Lawn density"; Green = Independent "Blade height"; Blue = Blend "Blue" (Some "Worn earth" tile 2); Alpha = Unused }; Roughness Some (Constant 1); Metallic None }, GrassEffect with qualified sources and band fields removed)` |
| `SchoolGlass` | `Pbr` + `WindowFade Imported (0, 0, -1)` | `Window { Inside = (0, 0, -1) }` |
| `ActorStandard` | `Cel` + `Imported` + `ActorSettings` (face lighting, outlines) | `AnimeActor` |
| (any further cel imported definitions) | `Cel` + `Imported` + settings | `AnimeActor` |

Set PrimaryName to Ground and ExtraMaps to empty. Qualify all existing bindings and paint references with Primary. Keep all assignments, the actor default, original reference metadata, hashes and `paint/*.splat` bytes.

Wrap maximum slope and the 14 retained numeric contrast and shading values in Constant during format 14 conversion. Preserve the six existing binding modes and qualify painted sources with Primary. Keep RGB values unchanged.
