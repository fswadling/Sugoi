---

description: "Task list — Simplify shader programs"
---

# Tasks: Simplify shader programs

**Input**: Design documents from `/specs/132-simplify-shader-programs/`

**Prerequisites**: plan.md, spec.md, research.md (D1–D16), data-model.md, contracts/authoring.md, contracts/rendering.md, quickstart.md

**Tests**: Headless tasks are included because the spec's measurable outcomes (SC-001, SC-002, SC-003, SC-005, SC-007, SC-008) are verified by the existing xUnit suites; appearance and performance outcomes (SC-004, SC-006) are verified by the `quickstart.md` walkthrough, and SC-009 is covered by both (xUnit in T018/T022/T023/T027, editor/playback observation in the T024 walkthrough).

**Organization**: Phase 2 includes the multi-map data and rendering changes in a migration that leaves the whole solution and
the test suite building and passing against the four-program model, including the mechanical
rewrite of every module that references the removed types. Phases 3–5 then deliver each user
story's authoring additions, editor presentation, tests and acceptance walkthrough.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependencies on incomplete tasks)
- **[Story]**: Which user story this task belongs to (US1, US2, US3)
- Include exact file paths in descriptions

## Path Conventions

Single F# desktop project at the repository root: `core/`, `world/`, `render/`, `state/`,
`screen/`, `editor/`, `mcp/`, `shaders/`, `test/`, `docs/`. No new module and no `Sugoi.fsproj`
compile-order change (plan "Structure Decision").

---

## Phase 1: Setup

**Purpose**: Confirm the baseline and capture the pre-change references the conversion must match.

- [ ] T001 Verify the baseline and capture pre-change references: run the `quickstart.md` shader comparison for the current shader set (`static`, `static-cel`, `texture`, `texture-pbr`, `texture-cel`, `layered`, `layered-pbr`, `layered-cel`, `window`, `window-cel`, `grass.vert`, `grass-pbr`, `grass-cel`, `mesh.vert`, `cel`, `outline`), `dotnet build Sugoi.fsproj`, `dotnet build test/Sugoi.Tests.fsproj` and `dotnet test test/Sugoi.Tests.fsproj`; capture matched pre-change views of the bundled school scene (lawn with path paint and wind, windows from inside and outside, opaque window frames, actor face/outline from two light angles) for SC-004; record the reference machine and PBR benchmark route (`specs/129-procedural-grass/quickstart.md`); copy the current format 13 `project.manifest` outside the repo for the conversion comparison. (Baseline builds, the shader comparison and the test suite were verified; the pre-change school-scene captures still require a human at a GPU.)

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Replace the composition model with the four-program model across the core types,
library, resolution, paint projection, references, rendering, shaders and project codec, and
mechanically migrate every remaining caller (editors, Inspector, Shader panel, MCP tools, state,
screen) so the **whole solution and the test suite build and pass**.

**⚠️ CRITICAL**: No user story work can begin until this phase is complete and
`dotnet build Sugoi.fsproj`, `dotnet build test/Sugoi.Tests.fsproj` and
`dotnet test test/Sugoi.Tests.fsproj` pass.

- [X] T002 Define `PaintMapId`, `PaintSource`, `ExtraMap`, `ExtraChannels` and the sparse `PaintSet` in `core/SplatMap.fs`. Add `PrimaryName`, `ExtraMaps` and independent-only `ExtraChannels` to `Ground`. Use PaintSource for painted scalars. Rewrite the authored model in `core/Surface.fs` per `data-model.md` §1–§6 and `contracts/authoring.md`: add `LayeredTexture`, `GroundBase` (`ImportedBase | ProjectBase of LayeredTexture`), `ChannelDefinition` (`Unused | Blend of Name * Texture option | Independent of Name`), `[<Struct>] GroundChannels = { Red; Green; Blue; Alpha : ChannelDefinition }` with `allUnusedChannels` and `channelDefinition`, `Ground`, `ScalarEndpoint`, `ScalarBinding`, `StaticProgram` (`Standard of Ground | Window of Inside : Vector3 | Grass of Ground * Grass.GrassEffect`), `ActorProgram` (`AnimeActor`), `Program`, `ShaderDefinition = { Name; Program }`, `[<Struct>] StaticShaderReference`, `[<Struct>] ActorShaderReference`, `ActorAssignment`, `StaticAssignment { Shader : StaticShaderReference option; Overrides : ParameterOverrides }`, `SlotAssignment`, `Assignments`, `PartSurface`; reduce `Technique` to `StaticPbr | StaticWindowPbr | StaticTexturePbr | StaticLayeredPbr | StaticDiagnostic | ActorCel | ActorOutline`; program/ground/channel/binding/assignment validation and technique mapping; delete `Composition`, `Lighting`, `Expression`, `LayeredSurface`, `ChannelDeclaration`, `ActorSettings`, `isActorEligible`, `isTextureEligible`, `effectiveDeclarations`, the implicit-Blend logic and the helpers/constants that reference them (`importedPbr`, `actorDefault`, `defaultComposition`, `withLighting`, `tryWrapFade`, `removeWrapper`, `flipExpression`, `flipComposition`, `expressionPath`, `issueLabel`, `removeGrass`, `layeredHasContentBeyondGrass`), replacing `importedPbr` with `defaultGround`; keep/adapt window inside-direction flip helpers for `Window` only. Define `ScalarBinding<'Zero>` in `core/SplatMap.fs` and specialise it for material endpoints in Surface and numeric endpoints in Grass (D16).
- [X] T003 Use the numeric scalar alias for all 21 fields, update CPU evaluation and consumer enumeration, and validate all feasible endpoint pairs per data-model §3 in `core/Grass.fs`. Trim the grass shading record in `core/Grass.fs` per `data-model.md` §3: remove `BandLow`, `BandHigh`, `BandSoftness` from `GrassShading`/`defaultShading`, remove `bandThresholdRange`, `bandSoftnessMinimum`, `bandSoftnessMaximum`, the band ordering/range validation in `validateShading`, the `celBand` mirror and `smoothstep` helper if unused; preserve ranges and shading equations. Update validateEffect, numeric defaults and the CPU mirrors for painted controls.
- [X] T004 Rewrite `core/ShaderLibrary.fs` per `data-model.md` §4 and `contracts/authoring.md` "Library and conversion rules": definitions carry one `Program`; family-typed resolution (static references resolve only `Standard`/`Window`/`Grass`, actor references only `AnimeActor`, with diagnostics naming the definition and target family); program-preserving edits (`tryEditStandard`/`tryEditWindow`/`tryEditGrass` or one program-keyed edit that refuses a program change); Standard ↔ Grass conversion (`convertToGrass` adds `Grass.defaultEffect`, `convertToStandard` discards only the grass effect, ground/channels/bindings preserved); keep `tryCreate`, `tryDuplicate`, `tryRename`, `tryRemove`, texture-reference validation, texture renaming rewrites; **delete** the test-only projections `requiredPrograms`, `requiredTechniquesForDefinition` and `techniquesForComposition` (research D13) together with `actorSettingsFor`, `actorSettingsOf`, `isActorCompatible`, `trySetActorSettings` and actor-settings validation. Retain map IDs on copy and conversion. Reject duplicate IDs, name collisions, dangling sources and removal while bound. Guard map removal for all 21 grass controls, including disabled grass.
- [X] T005 [P] Update `world/SurfaceResolver.fs` to typed static references and the retained techniques per `contracts/rendering.md` (research D12): `Standard` resolves by ground kind with precedence selection validity → program/geometry → ground kind → consumed-map damage: a **plain** ground (no `Blend` channel texture, no roughness/metallic binding) gives `StaticPbr` (imported base, any alpha mode — `Gltf.Opaque`/`Gltf.Mask` on `PbrOpaque`, `Gltf.Blend` on `PbrBlend`) or `StaticTexturePbr` (project base, `Gltf.Opaque` only), and binds no paint array even when its maps carry samples; a **layered** ground (any `Blend` channel texture or any roughness/metallic binding, constant or painted, using the existing zero-coverage binding when no paint map exists) gives `StaticLayeredPbr` on `Gltf.Opaque`; target paint never selects the technique; a project-texture or layered ground on `Gltf.Mask`/`Gltf.Blend` stays `StaticDiagnostic`; `Window` resolves to `StaticWindowPbr` on `Gltf.Blend` submeshes (valid bounds carry inside from `Window.Inside`/`Overrides.Inside`; invalid bounds suppress the fade with `Data0.W = 0`, as today) and `StaticPbr` otherwise; `Grass` resolves opaque submeshes to `StaticLayeredPbr` and non-opaque to `StaticDiagnostic`; a damaged map resolves the draw to `StaticDiagnostic` only when the draw consumes it (Primary on a layered ground, or the source map of a painted scalar/grass binding, with grass bindings consuming only while `Enabled` is true); `AnimeActor` resolves to `ActorCel`/`ActorOutline` and the missing/damaged actor appearance keeps its skinned diagnostic; preserve inheritance, nearest explicit selection, window override scope, and missing/damaged selection diagnostics; keep `hasActiveParameterBinding`'s meaning over `Ground`. Resolve paint set keys and qualified bindings per slot, including extra-only paint.
- [X] T006 [P] Update library-change validation in `world/ShaderUses.fs` to programs and typed references: missing definitions, wrong-family names, target/mesh eligibility (window glass, opaque layered targets, actor-only references), inside override only against a resolved `Window`, channel-definition conflicts and Blend-budget proofs, default-actor and registered-scenario references, and the rewrite helpers for rename. Validate the union of slot maps by ID across live and registered uses.
- [X] T007 [P] Update paint role, label and consumer projection to `Ground` channel definitions in `world/PaintRoles.fs`, `world/PaintTarget.fs`, `world/PaintRequirements.fs` and `world/PaintStore.fs` (`data-model.md` §2, research D10, `contracts/authoring.md`): the authored definition contributes `Blend → ChannelRole.Blend`, `Independent → ChannelRole.Independent`, and **`Unused` → no declaration** — so a channel no definition declares keeps the map's retained/dormant role and a shared map with `Blend` on one slot and `Unused` on another reports no conflict; consumers and labels come from active channel definitions plus `Roughness`/`Metallic` and grass bindings; painted bindings must reference an active (`Blend`/`Independent`) channel; keep the 100 % Blend budget, dormant-sample and damaged-paint behaviour and never rewrite map bytes. Key roles, labels, requirements and storage by target and map ID. Check compatible layouts, keep extra lanes independent and preserve dormant entries. Implement lazy array uploads, zero fallback and slice refresh in PaintStore. Include every lighting, clump and slope binding in source discovery, labels and damage checks.
- [X] T008 [P] Move actor/static references into the world, state, screen and spawn layers: `world/Entity.fs` (`ActorState.Shader : ActorShaderReference option`), `world/Actor.fs`, `world/ZoneTemplate.fs`, `world/EnvironmentLayer.fs`, `world/Zone.fs`, `world/ActorRender.fs`, `world/ScenarioZone.fs` (assignment comparison compiles over the struct references); `state/Command.fs` (typed `ActorShaderSet`/`SetDefaultActorShader` payloads, actor-settings command removed), `state/GameplayState.fs` (`DefaultActorShader : ActorShaderReference option`, reload/validate/preview/restore paths), `state/Undo.fs` (typed default-actor restore and validation), `state/CueEngine.fs` (actor spawn), `state/EditorState.fs` (channel/picker buffers, selected paint map ID; remove `ConversionDefinition`/`ConversionWarningLines`), `state/ScenarioFork.fs` (staged-scenario paint validation and comparison over the sparse map-keyed `PaintSet`), `state/Benchmark.fs` (`fixtureLibrary`/`enableGrass` over programs, plus a multi-map fixture — one primary and two extras carrying a painted grass binding and a painted scalar — for the SC-008 measurement); `screen/GameplayScreen.fs` (persist/reload), `screen/ScreenManager.fs` (default-actor copy), `editor/Spawning.fs` (spawn with the typed default reference); remove `Selection.setActorSettings` and the `trySetActorSettings` call path. Propagate sparse paint sets through props, layers, staging, duplication, streaming and registration (`world/Entity.fs`, `world/EnvironmentLayer.fs`, `world/Zone.fs`, `world/ZoneTemplate.fs`, `world/ScenarioZone.fs` paint equality, `state/GameplayState.fs`, `state/ScenarioFork.fs`). Include map ID in stroke state, commands, recovery, undo and redo. Add an SC-009 benchmark variant with painted brightness, transmission and root shades sharing a lighting map.
- [X] T009 [P] Reduce the render technique set: in `render/Gpu.fs` delete the `CelOpaque`, `CelBlend`, `CelWindow`, `TextureCelOpaque`, `LayeredCelOpaque` static pipelines and `GrassPipelineSet.GrassCel` (keep `PbrOpaque`, `PbrBlend`, `PbrWindow`, `TexturePbrOpaque`, `LayeredPbrOpaque`, actor cel/outline); in `render/SurfaceBinding.fs` move `StaticDiagnostic` onto the PBR path — `samplerCount StaticDiagnostic = 4u`, `staticPipeline StaticDiagnostic → pipelines.PbrOpaque`, keep the no-bindings guard and `diagnosticMaterial`, and drop the removals from the technique switches; update the technique switches in `render/Mesh.fs`, `render/StaticMesh.fs` and **`world/EnvironmentBatch.fs`** (no cel static branches); in **`world/GrassBatch.fs`** drop `shading.BandLow`/`BandHigh`/`BandSoftness` from the snapshot hash and remove the `StaticLayeredCel` branch; in `render/Grass.fs` resize staging and pushes to 624 vertex and 64 fragment bytes. Pack 21 descriptors, update feature flags including lighting-only paint, slope handling and all snapshot hashes. Pack qualified indices in both batch paths and uniform writers. Include slice mapping and sample revisions in cache keys. Bind compatible array views including the empty case per rendering contract. A disabled grass effect contributes no grass-only slices or consumers.
- [X] T010 [P] Update the shaders per `contracts/rendering.md`: delete `shaders/static-cel.frag`, `shaders/static-cel.frag.spv`, `shaders/texture-cel.frag`, `shaders/texture-cel.frag.spv`, `shaders/layered-cel.frag`, `shaders/layered-cel.frag.spv`, `shaders/window-cel.frag`, `shaders/window-cel.frag.spv`, `shaders/grass-cel.frag`, `shaders/grass-cel.frag.spv`; remove `grassCelBand` (and the cel band constants) from `shaders/common/grass.glsl`; in `shaders/grass-pbr.frag` consume flat root shading values, retaining live diffuse and transmission. Implement D8 root evaluation for all 21 controls in the vertex shader, including painted slope eligibility and matching varying declarations; update `shaders/common/layered-material.glsl`, `shaders/layered-pbr.frag`, `shaders/grass.vert` and grass helpers for array sampling, zero coverage, primary albedo and packed indices. Recompile all affected SPIR-V including grass.vert.
- [X] T011 Update `world/Project.fs` to format 14 per `contracts/authoring.md` and `data-model.md` §7: `projectVersion = 14`; replace `ExpressionDto`/`CompositionDto`/`LayeredSurfaceDto`/`ChannelDeclarationDto`/`ActorSettingsDto` with `ProgramDto` (`Standard of GroundDto | Window of Vec3Dto | Grass of GroundDto * GrassDto | AnimeActor`), `GroundDto` (base, `Channels : GroundChannelsDto`, roughness/metallic), `GroundBaseDto`, `[<SymbolicExpansion>] GroundChannelsDto` (`Red`/`Green`/`Blue`/`Alpha : ChannelDefinitionDto`), `ChannelDefinitionDto`; drop the three band fields from `GrassShadingDto`; accept only version 14 (13 and older refused with the unsupported-version message); decode static assignment names into `StaticShaderReference` and actor names into `ActorShaderReference` with family checks naming the definition/assignment; raw-symbol validation of program records, the four `Channels` keys (missing, duplicated or unknown — Prime would default the missing field and ignore the duplicate), texture ownership, names and numbers; thread definition names into errors; encode PrimaryName, ExtraMaps, both qualified bindings and keyed Paints arrays on PropDto and PartPaintDto. Validate raw IDs, map names, roles, layouts and source references. Enumerate every map including dormant and damaged entries in save, reload and registration. Use GrassBindingDto for all 21 controls. Reject untagged scalar fields, material-only endpoints and invalid ranges or ordering.
- [X] T012 Convert the bundled `project.manifest` directly to format 14 (`data-model.md` §9) by running the new codec over the converted in-memory library (generate the text, do not hand-edit): `Standard` → `Standard`, `SchoolGlass` → `Window (0,0,-1)`, `Grass` → `Grass` with `Channels = { Red = Independent "Lawn density"; Green = Independent "Blade height"; Blue = Blend "Blue" (Some "Worn earth" tile 2); Alpha = Unused }`, `Roughness Some (Constant 1)`, `Metallic None`, and `ActorStandard` (+ any other cel imported definition) → `AnimeActor`; preserve definition names, assignments, the actor default, paint references and `paint/*.splat`. `test/fixtures/midori-fades.txt` is a window-fade expectation table and encodes no composition — verify it is unchanged by the conversion and only adjust it if the converted window assignments genuinely differ. Use Primary for all original references and painted sources, Ground as its display name and empty ExtraMaps. Compare blob hashes. Wrap maximum slope and all retained colour contrast and shading numbers as constants. Preserve RGB fields and existing binding values.
- [X] T013 Mechanically migrate the remaining call sites so the solution compiles against the program model (map-aware call sites, with authoring controls in US2): `editor/SurfaceEditor.fs` (program editors over `Ground`/`Window`/`GrassEffect`, lighting selector/expression stack/band rows gone), `editor/ShaderPanel.fs` (program editor host, default-actor picker typed, face-lighting/outline checkboxes and `drawCapturingActorSettings` gone), `editor/Inspector.fs` (assignment and paint rows over the new types), `editor/Selection.fs` (typed edit/create/actor-default entry points), `editor/ShaderUsage.fs` (delete `conversionNoticeForUses`, `conversionWarningLinesForUses`, `compositionConversionNotice`, `conversionWarningLinesCached`, `actorDefaultUsesFor`, `useContext` and the matching `State.EditorState` cache fields — only Standard ↔ Grass conversion remains and it never leaves the static family), `editor/ScenarioPanel.fs` (replace `resourcesOf` over `Surface.Expression` with `Ground` base/channel texture discovery), `editor/TexturePanel.fs` (ground texture references); `mcp/Tools.fs` and `mcp/Service.fs` (typed default actor reference, `Project.encodeWith`, `set_actor_shader`/`list_actor_shaders` compile over typed references).
- [X] T014 Bring `test/` back to a green build against the program model: replace composition/expression/layered/actor-settings fixtures in `test/TestSupport.fs` and the dependent suites — `test/ZoneTests.fs`, `test/EnvironmentLayerTests.fs`, `test/ScenarioTests.fs`, `test/ScenarioForkTests.fs`, `test/PaintStoreTests.fs`, `test/PaintTargetTests.fs`, `test/PaintToolTests.fs`, `test/FadeTests.fs`, `test/CelTests.fs`, `test/EnvironmentBatchTests.fs`, `test/GrassBatchTests.fs`, `test/BenchmarkTests.fs`, `test/McpTests.fs`, `test/ProjectTests.fs`, `test/GrassTests.fs`, `test/GrassIntegrationTests.fs`, `test/SelectionTests.fs`, `test/ShaderLibraryTests.fs`, `test/ShaderPanelTests.fs`, `test/SurfaceTests.fs`, `test/TexturePanelTests.fs`, `test/TextureLibraryTests.fs`, `test/ActorTests.fs`, `test/SpawningTests.fs` — delete static-cel, actor-toggle, conversion-notice and `requiredPrograms` assertions, and confirm `dotnet build test/Sugoi.Tests.fsproj` and `dotnet test test/Sugoi.Tests.fsproj` pass. Update grass fixtures and CPU mirrors for 21 bindings and revised uniform lengths.

**Checkpoint**: the solution and tests build and pass against the four-program model; the bundled
project loads at format 14 and the school scene renders from the converted definitions.

---

## Phase 3: User Story 1 - Choose a program that fits the object (Priority: P1) 🎯 MVP

**Goal**: Authors pick a program at creation and edit only that program's settings; static pickers offer Standard/Window/Grass and actor pickers offer AnimeActor; Window keeps its fade and inside direction, AnimeActor keeps its body/face/outline appearance with no toggles.

**Independent Test**: Create one definition of each program (`editor/SurfaceEditor.fs` create picker); inspect the controls shown for each; assign each to an environment part, a prop, a material slot and an actor; confirm the pickers exclude the wrong family and the saved project contains no actor toggles; run `test/SurfaceTests.fs`, `test/ShaderLibraryTests.fs`, `test/EnvironmentLayerTests.fs`, `test/ShaderPanelTests.fs`.

### Implementation for User Story 1

- [X] T015 [US1] Rebuild the Shaders panel editors in `editor/SurfaceEditor.fs` and `editor/ShaderPanel.fs` per `contracts/authoring.md` "Editor contract": add a create-program picker (Standard, Window, Grass, AnimeActor) plus name field and Create, and ensure the editing area renders only the selected definition's program — Standard (base imported/project texture + tile metres; the four primary channel rows: role Unused/Blend/Independent, active name, texture picker and tile metres for Blend; roughness and metallic mapping rows with constant value or painted channel/endpoints/`OriginalMaterial`), Window (inside X/Y/Z rows), Grass (Standard ground editor plus the existing grass rows with the band rows removed), AnimeActor (read-only note); confirm no lighting-model selector, expression/modifier stack, face-lighting or outline widget remains. Use the common Constant/Painted row for all 21 Grass scalars per the authoring contract, including the shared qualified binding picker (active map/channel pairs, including primary Blend channels) so lighting and slope mode changes are editable in US1; switching a Painted binding back to Constant proposes the zero endpoint and an invalid switch is refused atomically naming the conflicting bindings. Preserve colour pickers, contrast reset and undo.
- [X] T016 [US1] Filter assignment pickers by program family and restrict the inside override: in `editor/Inspector.fs` (layer, prop, part and material-slot shader pickers) offer Standard/Window/Grass definitions only; in the actor assignment picker and the project actor-default picker (`editor/Inspector.fs`, `editor/ShaderPanel.fs`, `editor/ScenarioPanel.fs` and any other shader-name picker) offer AnimeActor definitions only; show the per-assignment inside-direction override row only when the assignment resolves to a `Window` definition; keep preview/commit and one-undo-step behaviour.

### Tests for User Story 1

- [X] T017 [P] [US1] Extend `test/SurfaceTests.fs`, `test/ShaderLibraryTests.fs` and `test/EnvironmentLayerTests.fs`: four-program validation; `GroundChannels` rules (active names nonblank/duplicate/unknown texture, texture only on `Blend`, painted binding on `Unused`); technique mapping per program/submesh (imported opaque/masked/blend, project base, layered, grass, window) with precedence: extra-only paint consumed by a painted roughness/metallic binding selects `StaticLayeredPbr`, while paint on an unconsumed extra map or an `Unused` channel leaves a plain ground on `StaticPbr`/`StaticTexturePbr` and binds no array; a project-texture or layered ground is rejected on `Gltf.Mask`/`Gltf.Blend` while an imported base accepts all alpha modes; a `Window` with invalid bounds keeps `StaticWindowPbr` with the fade suppressed; a damaged consumed map forces `StaticDiagnostic` while a damaged dormant map or a damaged map on a plain ground renders normally; a constant roughness/metallic binding selecting the layered path on an unused-channel ground; qualified scalar bindings (a declared map and an active channel on that map, with an undeclared map, an absent extra lane or an `Unused` channel refused); actor/static reference family rejection with the definition named; program-preserving edits; Window inside/override rules; AnimeActor carries no settings; missing static shader and missing actor shader resolving to their diagnostics.
- [X] T018 [P] [US1] Extend `test/ShaderPanelTests.fs`: native frames over each program's editor (Standard, Window, Grass, AnimeActor) show only that program's controls and no lighting-model selector or face-lighting/outline widgets (the grass lighting-shaping controls remain available), and idle frames stay inert; create with each program kind succeeds and opens the definition. Exercise lighting and slope mode changes, endpoint preview, cancellation, reset and one-step undo, including a Painted-to-Constant switch that would break ordering being refused with the definition unchanged; reset restores the four contrast bindings, the backlight tint and the ten shading bindings while the seven appearance bindings and paint stay unchanged.
- [ ] T019 [US1] Run the US1 / SC-001 acceptance walkthrough in `quickstart.md` (create one definition of each program, inspect pickers on layer/prop/slot/actor, saved `AnimeActor` text has no toggles, window fade from both sides with an inside-direction override, actor face lighting and outline appearance) and record pass/fail evidence in the result table. (Pending: requires a human at a GPU for the editor/playback walkthrough.)

**Checkpoint**: User Story 1 is functional and independently testable; the Shaders panel and pickers expose only program-appropriate controls.

---

## Phase 4: User Story 2 - Keep painting the ground and grass together (Priority: P1)

**Goal**: Standard and Grass share the ground material and four explicit channels per named map; Add/Remove grass converts in place preserving identity, ground, channel wiring and paint; the paint panel reads the new channel definitions; definition edits never rewrite samples.

**Independent Test**: Start with two placements sharing a Standard definition over imported ground; define Blue Blend (path texture), Red/Green Independent and Alpha; paint only one placement; convert Standard → Grass, disable/enable, Remove grass and undo; repeat over a project-texture base; run `test/SelectionTests.fs`, `test/GrassIntegrationTests.fs`, `test/PaintRolesTests.fs`, `test/PaintPersistenceTests.fs`, `test/TexturePanelTests.fs`.

### Implementation for User Story 2

- [X] T020 [US2] Add the Standard ↔ Grass conversion actions in `editor/SurfaceEditor.fs` ("Add grass" on Standard, "Remove grass" on Grass) routed through `editor/Selection.fs` to the `ShaderLibrary` conversion: one undo step, definition identity kept, ground/channel definitions/bindings and paint preserved, removal discards only the grass effect, `Enabled = false` is not a conversion, unchanged/rejected attempts leave library/history/paint untouched.
- [X] T021 [US2] Drive the paint and texture UI from the channel definitions: update `editor/PaintTool.fs` and the Inspector paint rows in `editor/Inspector.fs` to show each channel's definition (role, name, Blend texture), present `Unused` as unbound with no consumer and no role declaration (a shared map with `Blend` on one slot and `Unused` on another stays valid and unchanged), keep brush/erase/reset/recovery/streaming behaviour; update `editor/TexturePanel.fs` and texture-rename flows to the `Ground` base/channel texture references (`ShaderLibrary.rewriteTextureName`, `definitionsUsingTexture`). In `editor/SurfaceEditor.fs` implement extra map creation, naming, reorder, guarded removal and primary rename, and show map-qualified channel names in the binding pickers (added in T015) and in consumer lists. In the paint panel select by stable ID, disambiguate slot labels and scope each gesture and recovery to one map. Cancel on selection change.

### Tests for User Story 2

- [X] T022 [P] [US2] Extend `test/SelectionTests.fs` and `test/GrassIntegrationTests.fs`: Standard ↔ Grass conversion is one undo step and restores the previous definition on undo/redo; conversion preserves ground, channel definitions, bindings and paint samples; disabling retains grass settings; removing discards only grass settings; paint samples are byte-identical across conversions and shared edits. Exercise rename, reorder, removal guards, undo, fresh IDs on recreation and stable IDs across duplication. In `test/GrassBatchTests.fs` and `test/EnvironmentBatchTests.fs` verify packed sources, zero fallback, primary colour and invalidation after painting either of two Red channels. Check SC-009 CPU/GPU layout and inputs, lighting-only paint, slope thresholds, 24 distinct layers, cache invalidation, conversion and history, and that contrast reset restores the four contrast bindings, the backlight tint and the ten shading bindings in one undo step while preserving the seven appearance bindings and all paint samples. Confirm resident layers and texture memory follow only consumed maps: unused declarations and duplicated definitions allocate nothing, residency returns to its pre-preview level once a cancelled preview's resources retire with no growth across repeats, and a disabled grass effect allocates no grass-only layer.
- [X] T023 [P] [US2] Extend `test/SplatMapTests.fs`, `test/GrassTests.fs`, `test/PaintRolesTests.fs`, `test/PaintPersistenceTests.fs` and `test/TexturePanelTests.fs`: `PaintMapId` canonicalisation and lookup, `PaintSource` identity and sparse `PaintSet` merge; map-qualified grass bindings (`evaluateBinding` for each `PaintSource`, the zero endpoint when the source map has no paint or the slice is missing, and `validateEffect` refusing an undeclared map, an absent extra lane or an `Unused` channel); channel definitions drive roles, labels and consumers (`Blend`, `Independent`, `Unused` declaring nothing so retained/dormant roles survive and a `Blend`/`Unused` pair across slots is accepted); painted variables cannot reference `Unused`; Blend budget, dormant and damaged-paint rules hold; a shared Blue channel drives path coverage and grass density together; project-texture base painting and texture renames work over `Ground`. Extend `test/PaintStoreTests.fs`, `test/PaintTargetTests.fs` and `test/PaintToolTests.fs` for same-colour isolation, independent saturation, slot identity, extra-first allocation, cancellation, reset, dormant and damaged-entry recovery, streaming and per-placement history. Compare unaffected hashes. Table-test every grass scalar, numeric ranges, same-source and joint Blend ordering versus independent extrema and consumer labels per SC-009.
- [ ] T024 [US2] Run the US2 / SC-002, SC-003, SC-008 and SC-009 acceptance walkthrough in `quickstart.md` (primary and extra maps on imported and project-texture bases, 0/50/100 % coverage values, shared Blue channel 250 → 0 blades/m², painting one placement leaves the other untouched, conversion/undo/history, disable/enable) and record pass/fail evidence in the result table. (Pending: requires a human at a GPU for the editor/playback walkthrough.)

**Checkpoint**: User Story 2 works independently; painting, channels, conversions and undo preserve authored data and samples.

---

## Phase 5: User Story 3 - Open and maintain the existing project (Priority: P2)

**Goal**: The converted school project opens with each definition on the right program, rename/duplicate/delete/usage work over the new library and typed references, MCP adapts, and malformed or unsupported input is refused without losing accepted state.

**Independent Test**: Open the converted bundled project and compare against pre-change captures; rename, duplicate and delete an in-use definition; feed unsupported/malformed files; run `test/ProjectTests.fs`, `test/McpTests.fs`, `test/ShaderLibraryTests.fs`, `test/SelectionTests.fs`.

### Implementation for User Story 3

- [X] T025 [US3] Adapt usage listing and definition lifecycle in `editor/ShaderUsage.fs`, `editor/ShaderPanel.fs` and `editor/Selection.fs` to programs and typed references: live/saved/project uses list each definition's program; duplication copies the program; rename rewrites static references, actor references and the project actor default in one undo step; delete-in-use protection and deletion of unused definitions behave as before.
- [X] T026 [US3] Adapt the MCP surface in `mcp/Tools.fs` and `mcp/Service.fs` to typed references: `spawn_actor`/`set_actor_shader`/`list_actor_shaders` validate that the named definition is an `AnimeActor` definition, the default actor is an `ActorShaderReference`, and any shader-shaped error text names the offending definition; no new tool and no new authoring feature.

### Tests for User Story 3

- [X] T027 [P] [US3] Extend `test/ProjectTests.fs`: format 14 round-trip of all four programs (including a Window with a non-default inside and a Grass definition with channels, paint bindings and contrast); refusal of format 13 and older with `expected 14`; unknown program tag, wrong-program field, wrong-family static/actor reference, missing definition, channel-definition errors (missing/duplicate/unknown channel key, texture on Independent, duplicate name, unknown texture), painted binding on `Unused`, out-of-range numbers, and an inside override on a non-Window assignment are refused naming the definition/assignment with accepted data and history unchanged. Round-trip sparse and dormant paint, registered uses and extra map order. Reject duplicate target IDs, malformed, missing or undeclared-map binding sources, extra Blend, ambiguous names and incompatible layouts; a dormant target entry for a removed map round-trips. Round-trip all 21 binding fields and reject raw numbers, invalid endpoint forms and invalid paired gradients without changing accepted state.
- [X] T028 [P] [US3] Extend `test/McpTests.fs`, `test/ShaderLibraryTests.fs` and `test/SelectionTests.fs`: actor shader tools accept only `AnimeActor` definitions and reject a static name; `list_actor_shaders` lists only actor definitions; rename/duplicate/delete over programs; rename rewrites the actor default and registered references; unsupported/malformed reload leaves state and history usable.
- [ ] T029 [US3] Run the US3 acceptance walkthrough in `quickstart.md` for SC-004, SC-005 and SC-007 (converted school scene comparison against T001 captures at matched views; standard→Standard, SchoolGlass→Window, Grass→Grass, ActorStandard→AnimeActor; transparent and masked imported materials unchanged; missing static shader, missing actor shader and damaged consumed-map diagnostics with a damaged dormant map rendering normally; invalid/malformed/format 13 refusals; program surface review; create each program and edit Standard/Window/Grass without a build or restart, with AnimeActor created, assignable and read-only) and record pass/fail evidence in the result table. (Pending: requires a human at a GPU for the editor/playback walkthrough.)

**Checkpoint**: All three stories work independently; the converted project opens and maintains correctly and invalid input is refused safely.

---

## Phase 6: Polish & Cross-Cutting Concerns

**Purpose**: Documentation and the final validation sweep.

- [X] T030 [P] Update the living docs: `docs/ARCHITECTURE.md` (program model, fixed `GroundChannels` record, typed references/assignments, format 14, removed compositions/lighting/actor settings, deleted `requiredPrograms`), `docs/EDITOR_DESIGN.md` (Shaders panel per program, create picker, Add/Remove grass, filtered pickers, override row), `docs/RENDERING_NOTES.md` (retained pipelines, removed cel static/grass variants, diagnostics on the PBR path, 21 grass bindings, root sampling and uniform layout, alpha mode vs channel role), `docs/PROJECT_STRUCTURE.md` (manifest format 14 and module comments for `core/Surface.fs`, `core/ShaderLibrary.fs`, `world/Project.fs`, `screen/`). Document primary and extra roles, source IDs, paint selection and array sampling.
- [ ] T031 Run the final validation sweep per `quickstart.md`: the full `dotnet test` suite; the shader comparison for the surviving shaders plus confirmation the five cel shader sources and binaries are absent; the bundled `project.manifest` open/verify at format 14; the SC-004 post-change capture comparison against the T001 references (including the diagnostic paths); the SC-006 PBR benchmark (High, 1920 × 1080, 60 s route, ≥ 95 % of frames within 1/60 s); record all results in `quickstart.md`. Include SC-008 multi-map results and cost measurements from the `state/Benchmark.fs` multi-map fixture. Record SC-009 lighting, slope and performance observations — frame times, layer count and resident paint texture memory — alongside the SC-006 baseline. (Automated portion complete and recorded in `quickstart.md` on 2027-01-01: all 13 surviving shader binaries match their sources and the five cel sources/binaries are absent, `dotnet test` passed 1657/1657, and the bundled `project.manifest` opens and verifies at format 14. Pending: the SC-004 capture comparison, the SC-006 benchmark and the SC-008/SC-009 GPU measurements require a human at a GPU.)

---

## Dependencies & Execution Order

### Phase Dependencies

- **Setup (Phase 1)**: no dependencies; start immediately.
- **Foundational (Phase 2)**: depends on Setup; **blocks all user stories** and ends only when the
  solution and test suite build and pass.
  - T010 can run alongside T002. T003 follows T002 for PaintSource.
  - T004 depends on T002 and T003; T005–T009 depend on T002 and T004 (disjoint files,
    parallelisable with each other after T004).
  - T011 depends on T002–T008; T012 depends on T011; T013 depends on T002–T011 and must finish
    before the build is green; T014 depends on T002–T013.
- **User Stories (Phases 3–5)**: all depend on Foundational (green build).
  - **US1 (T015–T019)**: T015 then T016; T017 and T018 are parallel after T015–T016.
  - **US2 (T020–T024)**: T020 depends on T004 and T015; T021 on T007 and T015; T022–T023 on
    T020–T021; T024 on T020–T023.
  - **US3 (T025–T029)**: T025 depends on T015–T016; T026 on T008; T027–T028 on T011–T014 (and
    T025–T026); T029 on T025–T028.
- **Polish (Phase 6)**: depends on all desired stories; T030 and T031 run after T029.

### User Story Dependencies

- **US1 (P1)**: independent of US2/US3; delivers the MVP.
- **US2 (P1)**: uses US1's Standard/Grass editors; conversion actions and paint UI integrate with
  the foundational library/paint code.
- **US3 (P2)**: uses US1's editor/pickers; adds lifecycle, MCP and refusal coverage and the
  converted-project acceptance.

### Within Each User Story

- Implementation tasks before their test and acceptance tasks.
- Story tests verify the story's contracts on top of the green foundational build.

### Parallel Opportunities

- T002 ∥ T010 (core model and shaders), then T003 and T004 in order.
- T005 ∥ T006 ∥ T007 ∥ T008 ∥ T009 once T002/T004 are done (disjoint files).
- T017 ∥ T018 (different test files); T022 ∥ T023; T027 ∥ T028.
- T030 ∥ T031 after T029.

---

## Parallel Example: Foundational model, shaders and renderer

```text
Task: T002 core/Surface.fs program model (incl. GroundChannels record)
Task: T010 shaders: delete cel sources/binaries, root lighting and new uniform layouts, recompile
# after T002, complete T003 (grass bindings and shading) then T004 before this group:
Task: T005 world/SurfaceResolver.fs technique selection
Task: T006 world/ShaderUses.fs
Task: T007 world/PaintRoles.fs + PaintTarget/PaintRequirements/PaintStore (Unused declares no role)
Task: T008 world/state/screen typed references (Entity/Actor/ZoneTemplate/EnvironmentLayer/Zone/ActorRender/ScenarioZone/Command/GameplayState/Undo/CueEngine/EditorState/Benchmark/GameplayScreen/ScreenManager/Spawning)
Task: T009 render/Gpu.fs + SurfaceBinding/Mesh/StaticMesh + world/EnvironmentBatch.fs + world/GrassBatch.fs + render/Grass.fs binding uploads
```

## Parallel Example: User Story 1 tests

```text
Task: T017 test/SurfaceTests.fs + test/ShaderLibraryTests.fs + test/EnvironmentLayerTests.fs
Task: T018 test/ShaderPanelTests.fs
```

---

## Implementation Strategy

### MVP First (User Story 1 Only)

1. Complete Phase 1: Setup (T001).
2. Complete Phase 2: Foundational (T002–T014) — model, library, resolution, paint, references,
   rendering, shaders, codec, converted manifest, mechanical caller migration and a green test
   suite.
3. Complete Phase 3: User Story 1 (T015–T019).
4. **STOP and VALIDATE**: run `test/SurfaceTests.fs`, `test/ShaderLibraryTests.fs`,
   `test/EnvironmentLayerTests.fs`, `test/ShaderPanelTests.fs` and the US1 walkthrough; the Shaders
   panel and pickers expose only program-appropriate controls.

### Incremental Delivery

1. Setup + Foundational → four-program model live, bundled project at format 14, solution and
   suite green (build checkpoint reachable, unlike a model-first-then-editors split).
2. User Story 1 → per-program editors, typed pickers, no toggles → validate → demo (MVP).
3. User Story 2 → Standard ↔ Grass conversion, paint UI driven by channel definitions → validate.
4. User Story 3 → lifecycle/usage, MCP, format 14 refusal tests and converted-project acceptance.
5. Polish → docs and the final validation sweep (including the SC-006 benchmark).

---

## Notes

- [P] tasks = different files, no dependency on an incomplete task.
- [Story] label maps each story phase task to its user story.
- No new F# module and no `Sugoi.fsproj` compile-order change: new types live in
  `core/SplatMap.fs`, `core/Grass.fs`, `core/Surface.fs`, `core/ShaderLibrary.fs` and `world/Project.fs`.
- Every reference to a shader definition in code is family-typed; every refusal must name the
  definition or assignment and leave accepted data, history and file untouched.
- `Unused` declares no paint role; `Blend`/`Unused` across slots sharing a map is valid and dormant
  roles are never changed.
- Paint samples (`paint/*.splat` and in-memory maps) must never change across any definition edit or conversion.
- GPU-only appearance and performance (SC-004, SC-006) are accepted on the reference machine with
  `quickstart.md`.

---

## Phase 7: Convergence

- [X] T032 [US2] Add a headless residency regression test in `test/PaintStoreTests.fs` (using `PaintStore.residency` and the painted-store fixtures already there, with `GameplayState.previewShaderLibrary`/`restoreShaderLibrary` or the store refresh path if the preview cycle is driven from `test/SelectionTests.fs`): measure layers and texture bytes for a painted layered target and assert that an unused extra map declaration and an unassigned duplicated definition allocate no resident layers or bytes after refresh; that a disabled grass effect adds no grass-only array layer while the enabled effect does; and that repeated preview/cancel cycles of a painted Grass definition return residency to its pre-preview level once replaced arrays retire, with no growth across repeats. per SC-009 (partial)
- [X] T033 [US2] Add the combined headless SC-008 multi-map acceptance test in `test/GrassIntegrationTests.fs` (or `test/PaintToolTests.fs`): two placements sharing one layered definition with a four-texture primary map and two additional maps; paint same-colour sources on different maps at 0 %, 50 % and 100 % and assert each mapped value agrees with its endpoints within one paint step; paint all four independent channels of an extra map to full strength together; assert a stroke, erase, reset and recovery on one map leave every other map's and the other placement's samples byte-identical; assert one history entry per stroke; and assert identical source identities and samples after map rename, reorder, Standard ↔ Grass conversion, undo/redo, streaming and save/reload. per SC-008 (partial)
