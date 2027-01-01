# Authoring and persistence contract — Simplify shader programs

## Manifest format 14

`project.manifest` uses `Version 14`. Loading accepts **only** format 14; every other version
(including 13) is refused with the existing unsupported-version message
(`project: unsupported version N (expected 14)`) and is never reinterpreted as Standard. Saving
always writes format 14. The bundled `project.manifest` and maintained fixtures are converted
directly (see `data-model.md` §9). No migration loader is provided.

### Program DTOs

```text
ShaderDefinitionDto = { Name : string; Program : ProgramDto }

ProgramDto = Standard of GroundDto
           | Window of Vec3Dto
           | Grass of GroundDto * GrassDto
           | AnimeActor

GroundDto = { Base : GroundBaseDto
              PrimaryName : string
              ExtraMaps : ExtraMapDto array
              Channels : GroundChannelsDto
              Roughness : ScalarBindingDto option
              Metallic : ScalarBindingDto option }

GroundBaseDto = ImportedBase | ProjectBase of LayeredTextureDto
LayeredTextureDto = { Resource : string; TileMetres : float32 }

[<SymbolicExpansion>] GroundChannelsDto =
  { Red : ChannelDefinitionDto
    Green : ChannelDefinitionDto
    Blue : ChannelDefinitionDto
    Alpha : ChannelDefinitionDto }
ChannelDefinitionDto = Unused
                     | Blend of Name : string * Texture : LayeredTextureDto option
                     | Independent of Name : string

// Encodes as:
// [Channels [[Red [Independent "Lawn density"]]
//            [Green [Independent "Blade height"]]
//            [Blue [Blend "Blue" [Some [[Resource "Worn earth"] [TileMetres 2]]]]]
//            [Alpha Unused]]]

GrassDto = { Enabled : bool
             Density/Height/Width/Curvature/Variation/WindResponse : GrassBindingDto
             MaxSlopeDegrees : GrassBindingDto
             ColourMode : GrassColourModeDto
             Tint : Vec3Dto
             Custom : Vec3Dto
             Contrast : GrassContrastDto }        // Shading : GrassShadingDto (10 fields below)

GrassContrastDto = { ClumpBrightness/ClumpContrast/ColourGrouping/ColourPatchScale : GrassBindingDto
                     WarmTint : Vec3Dto
                     Shading : GrassShadingDto }
// Each of the ten fields below is a GrassBindingDto.
GrassShadingDto = { RootShadeSparse; RootShadeDense; TipLighten; Transmission; LeafGain
                    PerBladeLean; CurvatureLean; ClumpLean; DiffuseFloor; SlopeBias }
```

Structural rules on the encoded records:

- A definition's `Program` is exactly one tagged value. A record carrying another program's field
  (for example `Standard` with a `Grass` block, `Window` with `Channels`, `AnimeActor` with any
  setting) fails decode.
- `Channels` is a four-field record, so a missing, duplicated or reordered channel cannot exist in
  the model. The raw-symbol validator still rejects a `Channels` record with a missing, duplicated
  or unknown channel key, because Prime would otherwise default the missing field and ignore the
  duplicate. `Unused` carries no name; `Blend` always carries a name and may carry a texture;
  `Independent` always carries a name and no texture. Active names are nonblank, symbolically safe
  and unique among the four.
- `GrassShadingDto` has no band fields; a `BandLow`/`BandHigh`/`BandSoftness` field is an unknown
  field error.
- Assignment DTOs are unchanged in shape: static assignments keep
  `{ Shader : string option; Overrides : { Inside : Vec3Dto option } }`; actor assignments
  (`ActorStateDto.Shader`) and `DefaultActorShader` keep `string option`. Only paint-bearing prop and part records change outside definitions.

### Named paint sources and target data

```text
PaintMapIdDto = Primary | Extra of string
PaintSourceDto = { Map : PaintMapIdDto; Channel : PaintChannel }
ExtraMapDto = { Id : string; Name : string; Channels : ExtraChannelsDto }
ExtraChannelsDto = { Red : string option; Green : string option
                     Blue : string option; Alpha : string option }
ScalarBindingDto = Constant of float32 | Painted of PaintSourceDto * ScalarEndpointDto * float32
GrassBindingDto = Constant of float32 | Painted of PaintSourceDto * float32 * float32
MapPaintDto = { Map : PaintMapIdDto; Reference : PaintRefDto }
```

GroundDto.Channels always describes Primary. PrimaryName defaults to Ground on creation.
ExtraMaps stores display order. Extra IDs use canonical nonempty GUID strings. None means unused
and Some names an independent channel. For example, a height binding can encode as
`[Painted [[Map [Extra "7f3c4311-f705-4e2e-b07d-f9b5e11ad21b"]] [Channel Red]] 0.1 0.8]`.

Replace Paint on PropDto and PartPaintDto with Paints of type MapPaintDto array (the encoding of the model's sparse `PaintSet`). Write only
present entries in deterministic ID order, retaining dormant and damaged references. An empty
array means no paint. Preserve the existing per-map PaintRefDto and content-addressed blob
codec. Validate equal layouts and independent-only extra roles. An unavailable or corrupt blob
follows existing damaged-paint recovery for that ID. A binding to an undeclared map is invalid,
while a saved target entry without a current consumer is dormant and must round-trip. A damaged
entry that the resolved program does not consume is dormant for rendering — it never forces
`StaticDiagnostic` (see the rendering contract) — while staying listed for recovery in the paint
panel.

### Grass scalar encoding

Format 14 requires the same tagged GrassBindingDto for all 21 fields in data-model §3.
For example, `[Transmission [Constant 0.6]]` and
`[Transmission [Painted [[Map Primary] [Channel Blue]] 1.5 0.2]]` select different modes.
Convert formerly plain scalar values to Constant when rewriting the school project and fixtures.
Reject raw numbers, missing or repeated fields, invalid tags or arity, OriginalMaterial on grass,
non-finite values and any violation of the source, range or ordering rules in data-model §3.
Report the definition and offending fields. Apply the same checks to edits and previews.
Leave WarmTint, Tint, Custom, ColourMode and Enabled in their existing forms.

### Decode rules

| Input | Result |
| --- | --- |
| `Version 14` with a valid program library | accepted; names are resolved into `StaticShaderReference` / `ActorShaderReference` by target family |
| `Version` ≠ 14 (including 13) | refused: `project: unsupported version N (expected 14)` |
| unknown program tag, malformed program record, wrong-program field | refused naming the definition and field (raw-symbol error, or `shader definition '<name>': …`) |
| static reference naming an `AnimeActor` definition (or actor reference naming a static one) | refused naming the definition and the assignment/actor/default |
| static reference naming a definition that does not exist | refused naming the assignment and the missing definition (missing-reference diagnostic preserved) |
| missing/duplicate/unknown channel key in `Channels`, texture on `Unused`/`Independent`, duplicate active name, blank name | refused naming the definition and the channel |
| missing, empty or duplicate extra ID, duplicate map name, malformed extra RGBA record, texture or Blend on an extra | refused naming the definition and map |
| bare channel binding, undeclared map or inactive source | refused naming the definition and binding |
| duplicate target map ID, malformed ID, incompatible layout or extra role metadata | refused naming the target and map |
| base or channel texture resource not in the project texture library | refused naming the definition and the resource |
| painted binding on an `Unused` channel, out-of-range binding or scalar value | refused naming the definition and the binding |
| `Window` inside direction non-finite or zero | refused naming the definition |
| grass effect value non-finite/out of range or ordering broken | refused naming the definition and the setting (existing `validateContrast`/`validateEffect` wording) |
| an `Inside` override on an assignment whose resolved definition is not a `Window` | refused naming the assignment |

Every refusal leaves the previously accepted project, its history and the file untouched (existing
reload behaviour).

## Library and conversion rules

- One library holds both families; `ShaderDefinition = { Name; Program }`.
- Creation requires a program choice; each program starts with its defaults:
  `Standard (ImportedBase, four Unused channels, no bindings)`, `Window (0, 0, -1)`,
  `Grass (default ground, Grass.defaultEffect)`, `AnimeActor`.
- A definition keeps its program; edits change only that program's settings.
- **In-place conversion**: `Standard ground ↔ Grass (ground, Grass.defaultEffect)` /
  `Grass (ground, _) → Standard ground`. Identity, name, ground, channel definitions, bindings and
  paint are preserved; removing grass discards only the `GrassEffect`; `Enabled = false` is not a
  conversion. All other program changes are refused and require a new definition plus
  reassignment.
- Duplicate copies the program; rename rewrites live and registered references in the same family
  (including the actor default for an actor definition); delete in use stays refused.
- Every accepted edit or conversion is one `SetShaderLibrary` history step; an equal value is a
  no-op (no history, no write); a rejected edit changes nothing.

## Editor contract (`editor/SurfaceEditor.fs`, `editor/ShaderPanel.fs`, `editor/Inspector.fs`)

**Shaders panel** — list, create, edit, duplicate, rename, delete.

- Create row: a program picker (Standard, Window, Grass, AnimeActor) plus the name field and
  Create button. The created definition opens immediately.
- Editing area renders only the selected definition's program:
  - **Standard**: base (Imported / project texture with tile metres); the four primary channel rows
    (each: role `Unused` / `Blend` / `Independent`, name where active, texture picker where
    `Blend`, tile metres where a texture is set); roughness and metallic mapping rows
    (constant value or painted channel/endpoints/`OriginalMaterial`); no lighting selector, no
    expression stack, no grass rows.
  - **Window**: inside direction (X/Y/Z drag rows). No ground, grass or actor controls.
  - **Grass**: the Standard ground editor plus the existing grass rows (enabled checkbox,
    density/height/width/curvature/variation/wind-response bindings, max slope, colour mode with
    tint/custom pickers, the Colour contrast / Shading contrast / Lighting shaping groups with
    backlight picker, and Reset contrast to defaults); no cel band rows.
  - **AnimeActor**: a read-only note; no face-lighting, outline or other controls.
- **Add grass** (Standard) and **Remove grass** (Grass) are the only conversion actions, shown in
  the program editor; both commit one undo step and keep the definition name.
- Labels and ranges of retained grass controls are unchanged (spec 131 contract), except the band
  rows which are removed.

**Grass scalar controls** — use one Constant/Painted row for each of the 21 settings, including
maximum slope and the four colour contrast and ten shading controls. Show either a value or
an active map/channel picker with zero and full values. Preserve labels, units and ranges.
Initialise both endpoints from the constant when entering Painted. Commit only with a valid
source. Switching back proposes the zero endpoint as the constant and validates the whole
definition: a switch that would break a range or an ordering constraint (for example sparse root
shade 0.4 with dense root shade 0.7) is refused atomically with the conflicting bindings named
and the definition unchanged, and the author can type a valid constant instead. Include each painted setting in consumer labels
and removal checks. Reset contrast restores the four contrast bindings, WarmTint and all ten
shading bindings to their defaults. Preserve the other seven bindings and all samples.
Preview valid edits live. Cancel restores the prior definition. Reset and each completed edit
produce one undo step if changed.

**Map controls** — Standard and Grass expose primary rename and extra add, rename, reorder
and remove. Show four unused/independent rows per extra. Only primary offers Blend. Refuse
primary removal and list consumers blocking extra removal. Use one undoable library edit per
change. Binding pickers list active map/channel pairs, including primary Blend channels.

**Assignment pickers** — static targets (Inspector for layers, props, parts and material slots,
and any inline picker) offer `Standard`, `Window` and `Grass` definitions only. Actor targets
(actor assignment and the project actor default) offer `AnimeActor` definitions only. Choosing a
definition from the wrong family is impossible in the UI and is refused by validation if it
arrives from a file.

**Inside-direction override** — the per-assignment inside-direction row is shown only when the
resolution of that assignment lands on a `Window` definition; edits commit one undo step.

**Paint panel** — select a map above the four rows and preserve selection by ID. Show the
target’s union of slot declarations with slot labels for ambiguous names. Lock target, map and
channel for each gesture. Cancel an unfinished stroke on selection change. Commit one history
entry covering all changed lanes on that map. Scope erase, reset and damaged-map recovery to
the selected ID. Per-channel rows show the resolved ground's channel definition (role and name,
Blend texture where present); an `Unused` channel is shown as unbound and offers no consumer. An
`Unused` channel declares **no** paint role: it contributes nothing to role resolution and the
map's retained role (including a dormant `Blend`) is left alone, so a shared map with `Blend` on
one slot and `Unused` on another is valid and unchanged. Brush size/strength, painting, erasing,
target boundaries, undo/redo, reset, recovery, streaming and registration retain their behaviour per map, and no
shared-definition edit or conversion rewrites paint samples.

**MCP** — no new MCP tool; existing shader/preview/registration tools
that accept shader names keep working and now validate the family of the name against the target.
