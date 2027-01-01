# Implementation Plan: Simplify shader programs

**Branch**: `main` (feature directory `132-simplify-shader-programs`) | **Date**: 2027-01-01 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/132-simplify-shader-programs/spec.md`

## Summary

Replace the composable surface model — `Composition` (`Lighting` × `Expression`) with its nested
`Imported | WindowFade | Texture | Layered` tree, per-definition `ActorSettings` toggles and
implicit texture-implies-Blend declarations — with four explicit programs: **Standard**, **Window**,
**Grass** and **AnimeActor**. A library definition carries exactly one program and only that
program's settings, so lighting selectors, cel variants, outline switches, nested programs and
implicit channel declarations become unrepresentable. Standard and Grass share one `Ground`
record with a base, primary RGBA map, additional independent maps and optional scalar bindings.
Conversion preserves identity, ground, map IDs and paint. Window owns
the fading-glass behaviour and its inside direction; AnimeActor owns the skinned cel body, always-on
face lighting and outlines with no author controls. Static cel rendering and the cel grass variant
are removed (their shaders and pipelines are deleted). The library stays a single ordered map, but
references and assignments split into distinct static and actor families checked by the type system
and re-validated against external names on load. `project.manifest` moves to **format 14** with
direct program encoding; format 13 and older are refused (no general migration loader) and the
bundled school project is rewritten directly. Qualify bindings and target references by map ID. Preserve the school lawn, path and roughness on Primary.

## Technical Context

**Language/Version**: F# on .NET 10 (`Sugoi.fsproj`, `test/Sugoi.Tests.fsproj`), GLSL 450 compiled
to checked-in SPIR-V with `glslc -Ishaders`.

**Primary Dependencies**: Existing SDL3 / SDL_gpu pipelines and the layered material binding only.
Paint uses array textures in the existing sampler slots. Without adding passes, the retained programs reuse the
existing PBR static, project-texture, layered, window and actor (cel body + outline) graphics
programs and the PBR grass pass. Removed: `static-cel.frag`, `texture-cel.frag`, `layered-cel.frag`,
`window-cel.frag`, `grass-cel.frag` (sources and `.spv`) and their pipelines/techniques.

**Storage**: `project.manifest` moves from **format 13 to 14**. `ShaderDefinitionDto` becomes
`{ Name; Program : ProgramDto }` with `ProgramDto = Standard of GroundDto | Window of Vec3Dto |
Grass of GroundDto * GrassDto | AnimeActor`; `GroundDto` holds the base, a fixed
`GroundChannelsDto = { Red; Green; Blue; Alpha }` record of
`Unused | Blend(Name, LayeredTextureDto option) | Independent(Name)`, and the roughness/metallic
scalar bindings. Include PrimaryName and ExtraMaps. Qualify painted scalar and grass sources by ID.
Prop and part Paints arrays retain keyed blob references. GrassShadingDto loses three band fields. Use GrassBindingDto for every grass scalar. Assignments, actor assignments and `DefaultActorShader` keep plain names in the DTO
and are validated into typed references on load. Only format 14 is accepted; 13 and older fail
with the existing unsupported-version message. The bundled `project.manifest` is converted
directly and rewritten at format 14.

**Testing**: `dotnet test test/Sugoi.Tests.fsproj` (xUnit) plus `glslc -Ishaders` comparison of the
surviving shaders. Headless coverage replaces the composition tests with program tests across
`test/SurfaceTests.fs`, `test/ShaderLibraryTests.fs`, `test/EnvironmentLayerTests.fs` (technique
selection), `test/ProjectTests.fs`, `test/SelectionTests.fs`, `test/ShaderPanelTests.fs`,
`test/GrassTests.fs`, `test/GrassIntegrationTests.fs`, `test/GrassBatchTests.fs`,
`test/PaintRolesTests.fs`, `test/PaintPersistenceTests.fs`, `test/TexturePanelTests.fs`,
`test/McpTests.fs`, `test/ActorTests.fs`, `test/SpawningTests.fs` and the remaining suites that
build `Surface.Composition` values. GPU-only behaviour (program appearance, window fade from both
sides, actor face lighting and outlines, grass look) is accepted visually with `quickstart.md`.

**Target Platform**: Linux desktop (primary), SDL3 GPU capable. Reference machine and grass camera
route as recorded in `specs/129-procedural-grass/quickstart.md`.

**Project Type**: Single desktop F# game/editor application with domain clusters (`core/`, `render/`,
`world/`, `state/`, `editor/`, `shaders/`). The feature rewrites the authored surface/program model,
its library, resolution and editors, the project codec, the render technique set and the grass
shading record.

**Performance Goals**: Retain the Spec 129/131 target (spec SC-006): 60 FPS at 1920 × 1080 on High,
at least 95% of frames within 1/60 s over the fixed 60 s traversal of a 100 × 100 m meadow at 400
nominal blades/m². Program resolution stays a pure CPU lookup at attach/library-change time; the
render path resolves slice indices ahead of drawing and reuses samples from shared sources.
Reuse staging buffers for 624-byte grass vertex and 64-byte fragment uniforms. Measure additional slices and frame time for SC-008, and the painted-lighting fixture for SC-009 recording frame times, layer count and resident paint texture memory.

**Constraints**: No runtime shader composition, generation or compilation. No new paint tools,
cross-map texture blending, formats for paint payloads, or MCP surface beyond adapting references to the new typed
names; no water or new visual effects. Paint samples are never rewritten by a program edit or
conversion. Targets own sparse sets of same-layout maps. Only Primary supports Blend with the existing
100 % budget. Extra maps have only independent or unused channels. Every program edit and conversion is one undo
step; unchanged, cancelled and rejected edits leave data and history untouched. Invalid settings, a
wrong-family reference, an unknown program or a setting belonging to another program fail loudly
with the definition/assignment named and preserve the last accepted project and its history.

**Scale/Scope**: Four program types over one shared library; one `Ground` record shared by Standard
and Grass with a fixed four-field record per map; one typed reference/assignment split; format
14 replacing 13; five shader source/binary pairs and their pipelines deleted; three `GrassShading` fields,
the cel band math and the unused `requiredPrograms` projection deleted; all 21 grass scalars become
Constant/Painted bindings over one shared `ScalarBinding<'Zero>` union, resizing the grass
uniforms to a 624-byte vertex push and a 64-byte fragment push with root-evaluated controls;
`StaticDiagnostic` moved
from the cel pipeline onto the PBR static pipeline; the Shaders panel reorganised into
per-program editors with a create-program picker and a Standard ↔ Grass conversion; the bundled
project rewritten; roughly thirty source files across `core/`, `world/`, `render/`, `state/`,
`screen/`, `editor/`, `mcp/` and the corresponding test suites updated, with no new module or
`.fsproj` compile-order change.

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate | Assessment |
| --- | --- | --- |
| I. Minimalism | No speculative abstractions; only what the spec requires. | **Pass** — the four programs are a closed, engine-supplied set; `Ground` is shared by the two programs that have one; Window and AnimeActor carry the minimum settings they own. Cel static/grass variants, the `Expression` tree, `Lighting`, `ActorSettings` and implicit channel declarations are deleted rather than kept beside the new model. Named maps (D15) are spec-driven (FR-009, FR-016–018) and express their constraints in the types — one `GroundChannels` record per map, `ExtraChannels` as four optional names with no `Blend`/texture case, one `PaintSource` qualified by `PaintMapId` instead of a parallel per-map binding type; the 21 grass scalars (D16) reuse one `ScalarBinding<'Zero>` union (`GrassBinding` is an alias of it) rather than per-field binding types, so the extension adds fields, not abstractions. No new module or compile-order entry. |
| II. Fail Loudly | Expected failures use `Result`/diagnostics; broken invariants fail fast. | **Pass** — unknown program tokens, wrong-family references, cross-program settings, channel-definition conflicts, missing textures and out-of-range values are reported naming the definition or assignment; unsupported formats (including format 13) are refused rather than reinterpreted; the last accepted project and history survive every refusal. |
| III. Spec-First | Feature implemented only under this spec. | **Pass** — scope is limited to spec 132's four programs and their authoring, persistence, resolution and rendering consequences; water, new effects, new paint tools and shader generation are excluded. |
| IV. Data-Oriented Architecture | Records/DUs, structs for hot data, contiguous data. | **Pass** — `StaticProgram`/`ActorProgram`/`Program` and `ChannelDefinition` are closed discriminated unions carrying only their own settings; `Ground` (including the ordered `ExtraMaps` array), the fixed `[<Struct>] GroundChannels` record, `StaticAssignment` and the two references stay small struct-friendly values; target paint is a sparse `PaintSet` keyed by `PaintMapId`, resolved entries carry a compact slice mapping, and all 21 grass descriptors occupy one contiguous 624-byte vertex push. |
| V. Minimise GC Pressure | Hot path avoids allocations. | **Pass** — resolution stays at attach/library-change time; the consumed-map union and slice mapping are resolved before the draw loop, and extras that no binding resolves cost no fetch; reuse resized staging buffers and sample each consumed grass slice at most once per vertex invocation. |
| VI. Flat, Guard-First Style | Follow `AGENTS.md` flat guard-first conventions. | **Pass** — new validation, codec and conversion code uses early-return guards and failure arms before success; touched F# keeps the flat style without reformatting unrelated code. |

**Post-Phase 1 re-check**: Pass. No constitution violations require Complexity Tracking.

## Project Structure

### Documentation (this feature)

```text
specs/132-simplify-shader-programs/
├── plan.md              # This file (/speckit-plan command output)
├── research.md          # Phase 0 decisions (D1–D16)
├── data-model.md        # Program/ground/library/reference model, validation, conversion, format 14
├── quickstart.md        # Build/shader check, fixtures and SC-001–SC-009 acceptance guide
├── contracts/
│   ├── authoring.md     # Manifest format 14 DTOs, diagnostics and editor contract
│   └── rendering.md     # Program → technique/pipeline/shader contract, removed variants, uniforms
└── checklists/
    └── requirements.md  # Existing spec-quality checklist
```

### Source Code (repository root)

```text
Sugoi.fsproj             # unchanged file list and compile order (no new modules)
project.manifest         # converted directly and rewritten at format 14
shaders/
├── static-cel.frag      # deleted (+ .spv)
├── texture-cel.frag     # deleted (+ .spv)
├── layered-cel.frag     # deleted (+ .spv)
├── window-cel.frag      # deleted (+ .spv)
├── grass-cel.frag       # deleted (+ .spv)
├── grass-pbr.frag       # flat root shading inputs, live directional lighting, no cel bands
├── common/grass.glsl    # grassCelBand removed; colour clump, gust and lighting helpers retained
├── grass.vert, layered-pbr.frag, common/layered-material.glsl # map arrays and qualified sources
└── (static.frag/.vert, texture-pbr.frag/.vert, layered.vert, window.frag/.vert,
     cel.frag, outline.frag, mesh.vert, line, ui, skydome, pbr.glsl, cel.glsl,
     static-material.glsl, texture-material.glsl, window.glsl unchanged)
core/
├── Surface.fs           # programs replace compositions: StaticProgram (Standard | Window | Grass),
│                        # ActorProgram (AnimeActor), Program, Ground, GroundBase,
│                        # [<Struct>] GroundChannels = { Red; Green; Blue; Alpha : ChannelDefinition },
│                        # ChannelDefinition (Unused | Blend | Independent), typed references and
│                        # assignments, technique mapping, validation; Composition, Lighting,
│                        # Expression, LayeredSurface, ChannelDeclaration, ActorSettings and the
│                        # helpers that reference them removed
├── ShaderLibrary.fs     # definitions carry one Program; family-typed resolution; program-preserving
│                        # edits plus Standard ↔ Grass conversion; actor eligibility/settings helpers,
│                        # requiredPrograms, requiredTechniquesForDefinition and techniquesForComposition
│                        # (test-only projections) removed
├── Grass.fs             # GrassShading loses BandLow/BandHigh/BandSoftness and the band validation;
│                        # celBand mirror removed; `Grass` program payload carries Ground + GrassEffect
└── SplatMap.fs          # PaintMapId, PaintSource and sparse target paint sets, existing per-map codec
world/
├── Project.fs           # projectVersion 14; ProgramDto/GroundDto/GroundChannelsDto/ChannelDefinitionDto;
│                        # assignment and actor-default names validated into typed references on load;
│                        # format 13 and older refused
├── Entity.fs            # ActorState.Shader becomes ActorShaderReference option; prop/part paint
│                        # becomes a sparse map-keyed PaintSet
├── Actor.fs, ZoneTemplate.fs, EnvironmentLayer.fs, Zone.fs, ActorRender.fs # typed actor/static
│                        # references; staging, streaming and duplication carry the sparse paint set per map ID
├── ScenarioZone.fs      # assignment comparison over typed references; paint equality over map-keyed sets
├── SurfaceResolver.fs   # resolves typed static references against Standard/Window/Grass to the retained
│                        # PBR techniques; the ground kind (blend texture or roughness/metallic binding =
│                        # layered, else plain) selects the technique while target paint never does; project
│                        # textures require opaque geometry; alpha mode evaluated separately; diagnostics on
│                        # PBR only for consumed damaged maps; window override applies only to Window
├── ShaderUses.fs        # library-change validation over programs (name/role/family diagnostics)
├── EnvironmentBatch.fs  # technique set reduced; no cel static branches
├── GrassBatch.fs        # band fields dropped from the snapshot hash; no StaticLayeredCel branch
├── PaintRoles.fs        # role contribution from Ground channel definitions (Unused declares no role, so
│                        # retained/dormant roles survive); consumers/labels from active definitions and bindings
└── PaintTarget.fs, PaintRequirements.fs, PaintStore.fs  # adapt to Ground/channel definitions,
                         # keyed by target and map ID; array layers, zero fallback and slice refresh
render/
├── Gpu.fs               # remove StaticCel/StaticWindowCel/StaticTextureCel/StaticLayeredCel/GrassCel
│                        # pipelines; keep static, texture-PBR, layered-PBR, window, actor cel, outline
├── SurfaceBinding.fs    # StaticDiagnostic moves to PbrOpaque with 4 samplers; sampler counts per technique
├── Mesh.fs, StaticMesh.fs # technique switches reduced to the retained set
└── Grass.fs             # pack 21 scalar descriptors, resize both grass pushes
state/
├── Command.fs           # ActorShaderSet/SetDefaultActorShader payloads typed; actor-settings command
│                        # removed; map ID in stroke, recovery and undo payloads
├── GameplayState.fs     # DefaultActorShader : ActorShaderReference option; preview/restore paths;
│                        # sparse paint sets through staging and duplication
├── Undo.fs              # typed default-actor restore and validation paths; per-map paint steps
├── CueEngine.fs         # actor spawn uses the typed default reference
├── EditorState.fs       # channel/picker buffers, selected paint map ID; conversion-notice cache removed
├── ScenarioFork.fs      # staged-scenario paint validation over the sparse map-keyed paint set
└── Benchmark.fs         # fixtureLibrary/enableGrass over programs; multi-map fixture for SC-008
screen/
├── GameplayScreen.fs    # persist/reload carry the typed default actor reference
└── ScreenManager.fs     # copies the typed default actor reference
editor/
├── SurfaceEditor.fs     # per-program editors (Standard ground, Window inside, Grass ground+effect,
│                        # AnimeActor note), create-program picker, Add/Remove grass conversion;
│                        # lighting selector, expression/modifier stack, actor toggles removed
├── ShaderPanel.fs       # create picker excludes mismatched families; actor-default picker filtered;
│                        # actor settings controls removed
├── Inspector.fs         # static/actor assignment pickers filtered by family; override row for Window
├── Selection.fs         # program edits/conversions and actor default as typed references; one undo step
├── ShaderUsage.fs       # usage listing over the new library shape; conversion-notice machinery deleted
├── ScenarioPanel.fs     # resource discovery over Ground base/channel textures instead of Expression
├── Spawning.fs          # typed actor shader reference on spawn
└── TexturePanel.fs      # adapts to Ground base/channel texture references
mcp/
├── Tools.fs             # actor shader tools validate the AnimeActor family; typed default actor reference
└── Service.fs           # adapts to the typed default actor reference
test/
├── SurfaceTests.fs      # program/ground/channel-definition validation and technique mapping
├── ShaderLibraryTests.fs # typed resolution, family checks, conversions, renames (requiredPrograms tests deleted)
├── EnvironmentLayerTests.fs # technique selection: alpha modes, constant and painted bindings, diagnostics
├── ProjectTests.fs      # format 14 round-trip, refusal of 13 and unknown/wrong-family input
├── SelectionTests.fs    # edits/conversions as one undo step; rejected edits and no-ops
├── ShaderPanelTests.fs  # native frames over per-program editors; actor toggles absent
├── GrassTests.fs        # shading validation without band fields; mirror updates
├── GrassBatchTests.fs   # snapshot hash without band fields; no cel technique case
├── SplatMapTests.fs     # PaintMapId canonicalisation, PaintSource identity, sparse PaintSet merge
├── PaintStoreTests.fs, PaintTargetTests.fs, PaintToolTests.fs # per-map isolation, array slices,
│                        # extra-first allocation, cancellation, recovery, per-map history
├── ActorTests.fs, SpawningTests.fs # actor definitions without settings; typed default reference
├── GrassIntegrationTests.fs, PaintRolesTests.fs, PaintPersistenceTests.fs, TexturePanelTests.fs,
│   TextureLibraryTests.fs, ScenarioTests.fs, ScenarioForkTests.fs, McpTests.fs,
│   CelTests.fs          # adapted to the program model and typed references; obsolete cases deleted
└── (fixtures under test/fixtures/ updated where they encode compositions)
docs/
├── ARCHITECTURE.md      # surface/composition section rewritten for programs and typed references
├── EDITOR_DESIGN.md     # Shaders panel and pickers per program
├── RENDERING_NOTES.md   # retained pipelines, removed cel static/grass variants, grass uniform layouts
└── PROJECT_STRUCTURE.md # manifest format 14 note and module comments
```

**Structure Decision**: No new module and no `.fsproj` compile-order change. `core/SplatMap.fs`
(already compiled before `core/Grass.fs` and `core/Surface.fs`) gains the map identity, source and
sparse paint-set types; `core/Surface.fs`
keeps the authored model and techniques (it already owns them) and `core/ShaderLibrary.fs` keeps
definitions and resolution, so the typed program/reference split
lands where the composition types are today and every dependent cluster keeps its dependency
direction. `render/`, `world/`, `state/`, `screen/` and `editor/` shrink to the retained
programs: the cel static pipelines, cel grass shader, composition/expression DTOs, actor toggles,
conversion notices and the test-only `requiredPrograms` projection are removed rather than left
dormant. Grass keeps its Ground payload and explicit effect groups.

## Paintable grass settings (D16)

- T002–004 define the shared scalar binding in core/SplatMap.fs. Cover all 21 controls,
  including maximum slope, four colour controls and ten shading values. Validate endpoint
  ranges and ordering across feasible paint combinations. Preserve material-only endpoints.
- T005–010 include these bindings in consumer discovery, damage checks, previews, caches and
  the benchmark. Evaluate them at blade roots using the rendering contract. Keep scene light
  and view direction live. Test up to 24 layers with small maps.
- T011–015 and T021 update format 14, school conversion, fixtures and the common editor row.
  Preserve existing values and reset behaviour. Include all bindings in map-removal guards.
- T018, T022–024, T027 and T031 cover SC-009, including validation, history, uniform offsets,
  fixed-light comparisons, wind and rotating sunlight. Retain SC-004 and SC-006 as gates.

## Multiple maps across the pipeline (D15)

Each step names its tasks.

1. Define IDs and sources in core/SplatMap.fs before Grass and Surface. The shader owns the
   primary layout and ordered extra declarations. The part or prop owns sparse paint by ID.
   — T002, T003, T004.
2. Resolve roles, consumers, history and registration by target and ID. Keep unused references
   across unloaded scenarios. Validate layout and source identity before installing edits.
   — T006, T007, T008, T011.
3. Make PaintStore and both batch paths resolve array layers and invalidate previews together.
   Update GLSL and checked-in binaries. Preserve the four primary blend layers.
   — T005, T007, T009, T010.
4. Save keyed references in format 14. Convert original references and bindings to Primary.
   — T011, T012, T027.
5. Add map management to the shader editor and map selection to the paint tool. Run SC-008
   alongside the original one-map checks. — T021, T022, T023, T024.

## Delivery Order

Steps 1–4 also carry the D16 grass-binding work; see "Paintable grass settings (D16)" for its
task IDs.

1. **Model and validation** — add `PaintMapId`, `PaintSource`, `ScalarBinding<'Zero>`, `ExtraMap`,
   `ExtraChannels` and the sparse `PaintSet` to `core/SplatMap.fs`; rewrite `core/Surface.fs`
   around `Ground` (with `PrimaryName`, `ExtraMaps` and the fixed `GroundChannels` record),
   `ChannelDefinition`, `StaticProgram`, `ActorProgram`, `Program`, typed references/assignments
   and the reduced `Technique` set; remove
   `Composition`/`Lighting`/`Expression`/`LayeredSurface`/`ActorSettings` and the helpers that
   reference them; trim `core/Grass.fs` (band fields, band mirror, validation) and make all 21
   grass scalars `GrassBinding` with feasible-coverage ordering and updated CPU mirrors; drop
   `requiredPrograms` from `core/ShaderLibrary.fs`. Extend `test/SurfaceTests.fs`,
   `test/SplatMapTests.fs` and `test/GrassTests.fs` for program/ground/channel/map/grass-binding
   validation and technique mapping.
2. **Library and resolution** — update `core/ShaderLibrary.fs` (definitions carry one program,
   family-checked resolution, Standard ↔ Grass conversion, program-preserving edits, map IDs
   retained on copy/conversion, removal guarded while bound by any of the 21 bindings),
   `world/SurfaceResolver.fs`
   (technique precedence over ground kind, alpha mode, project-texture opacity and consumed-map
   damage, plus the on-PBR diagnostic), `world/ShaderUses.fs` (map union by ID across live and
   registered uses),
   `world/PaintRoles.fs` (channel definitions contribute roles; `Unused` declares none; roles,
   labels and consumers keyed by target and map ID, with all 21 grass bindings in source
   discovery, labels and damage checks) and the paint/resolution dependents
   (`PaintTarget`, `PaintRequirements`, `PaintStore` array layers, zero fallback and slice
   refresh) to the new types and reduced techniques.
3. **Render and shaders** — delete the five cel shader sources/binaries and their pipelines,
   update `render/Gpu.fs`, `render/SurfaceBinding.fs` (diagnostic on `PbrOpaque`, 4 samplers),
   `render/Mesh.fs`, `render/StaticMesh.fs`, `world/EnvironmentBatch.fs`, `world/GrassBatch.fs`
   and `render/Grass.fs` to the retained technique set (packed `4 × slice + channel` indices,
   slice-ordered array layers and cache keys, plus the 624-byte vertex and 64-byte fragment
   grass uniforms with 21 descriptors and updated batch hashes), and change `grass.vert`,
   `layered-pbr.frag`, `common/layered-material.glsl`, `grass-pbr.frag` and `common/grass.glsl` to
   sample paint arrays, evaluate all 21 controls at the blade root and drop cel bands. Recompile
   every affected `.spv`.
4. **Persistence** — `world/Project.fs` format 14 DTOs (`PrimaryName`, `ExtraMaps`, qualified
   bindings, keyed `Paints` on props and part paints, all 21 grass scalars tagged as
   `GrassBindingDto` with prior plain numbers wrapped as `Constant`), typed-reference and
   map/source validation plus feasible-coverage ordering, refusal of format 13 and older, and
   conversion of the bundled `project.manifest` to Primary;
   extend `test/ProjectTests.fs` and fixture-driven tests.
5. **Mechanical migration of every dependent module** — rewrite the editors, inspectors, MCP
   tools and state/screen call sites that reference the removed types so the whole solution
   compiles, carrying the sparse paint set through `state/ScenarioFork.fs`,
   `world/ScenarioZone.fs` and `world/ZoneTemplate.fs`: `editor/SurfaceEditor.fs`,
   `editor/ShaderPanel.fs` (actor default picker included), `editor/Inspector.fs`,
   `editor/Selection.fs`, `editor/ShaderUsage.fs` (conversion notices deleted),
   `editor/ScenarioPanel.fs`, `editor/Spawning.fs`, `editor/TexturePanel.fs`, `mcp/Tools.fs`,
   `mcp/Service.fs`, `state/Undo.fs`, `state/CueEngine.fs`, `screen/GameplayScreen.fs`,
   `screen/ScreenManager.fs`. Behaviour is preserved as far as the removed features allow; new
   authoring affordances (create-program picker, map management, paint-map selection, filtered
   pickers, conversion actions) belong to the user stories.
6. **Broad test adaptation and docs** — adapt the remaining test suites (including the missing
   static/actor diagnostic, damaged-paint, `Blend`/`Unused` shared-map and multi-map isolation
   regressions), update `docs/ARCHITECTURE.md`, `docs/EDITOR_DESIGN.md`,
   `docs/RENDERING_NOTES.md`, `docs/PROJECT_STRUCTURE.md`; run the full suite, shader comparison
   and the `quickstart.md` acceptance walkthrough.

## Complexity Tracking

No constitution violations; no tracking required.
