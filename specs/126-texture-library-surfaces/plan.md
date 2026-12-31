# Implementation Plan: Reusable texture library and texture surfaces

**Branch**: `126-texture-library-surfaces` | **Date**: 2026-12-31 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/126-texture-library-surfaces/spec.md`

## Summary

Add a reusable project-wide texture library whose images live in a dedicated recursive
`assets/textures/` directory, and a `Texture` surface that a shader definition can select for opaque
static geometry. Images are validated and retained as immutable source data once at project open;
role-specific GPU representations are prepared from that data (eagerly for current resources, on
selection for others) and stay resident for the session. There is no image watching, polling, hot
reload, revision coordination or demand-based residency. The authored library extends the format-9
project manifest, editor Textures panel, Shaders/Inspector surface UI, undo history, scenario
registration and external manifest reload. Rendering adds fixed texture PBR/cel shader programs,
local-XZ metre-based mapping, and resource-keyed draw groups. Existing environment LRU residency,
prop/actor eager loading and memory accounting remain unchanged.

## Technical Context

**Language/Version**: F# on .NET 10 (`Sugoi.fsproj`, `test/Sugoi.Tests.fsproj`).

**Primary Dependencies**: SDL3 / SDL_gpu (`SDL3-CS`), Dear ImGui (`native/cimgui` + custom
`cimgui_sdl3.cpp`), Prime symbolic expressions (`scvalue`/`scstring`), `TextureCompression` derived
BC7/BC5 codec (`libtexcodec.so`), xUnit tests. No new external dependencies.

**Storage**: `project.manifest` S-syntax at format 9 (optional `Textures` collection, required
`Albedo`, optional map fields); image files under `<project>/assets/textures/` resolved relative to
the project assets root; existing derived texture cache untouched.

**Testing**: `dotnet test test/Sugoi.Tests.fsproj` (xUnit). Headless tests with stand-in GPU bindings
where device creation is unavailable; GPU/shader checks on a desktop SDL3 GPU device.

**Target Platform**: Linux desktop (primary), SDL3 GPU capable.

**Project Type**: Single-desktop F# game/editor application with domain-clustered modules
(`core/`, `render/`, `world/`, `state/`, `editor/`, `mcp/`, `screen/`, `shaders/`).

**Performance Goals**: Project open decodes each image once and uploads only representations required
by current resources; after open, switching zones/layers and selecting another startup-loaded image
for a role perform zero image-file reads and (for already-resident representations) zero GPU uploads.
Rendering adds no per-frame allocations beyond existing group/draw patterns and stays within the
existing frame budget.

**Constraints**: No image watchers, polling, live image refresh, revision/generation machinery or
project-texture LRU/eviction. Do not alter environment, prop, actor or sky residency/accounting:
project representations live in a separate project table/`ProjectTextureBytes` counter and never
enter `Loader.Textures`, `Loader.ResidentTextureBytes` or the existing asset `TextureReport`.
Texture images may only come from `assets/textures/`. Keep F# compile order in `Sugoi.fsproj`; keep
shader SPIR-V binaries checked in and copied. Startup images are read once: fingerprint and decode
must use the same byte array (byte-based decode helper). GPU upload success must be verified at every
fallible stage (texture/sampler creation, staging creation/mapping, command submission) with cleanup
of partial allocations, not only around `createFromPrepared`. Roughness sampling follows existing
`static-material.glsl` convention: clamp to `0.05..1.0` to avoid zero-roughness PBR division by zero.
Preserve the existing manifest overwrite policy (persist-before-poll; later deliberate edits may
overwrite a rejected external file) and existing imported/window/cel/actor/transparent rendering
behaviour.

**Scale/Scope**: Project with tens of texture resources and a recursive `assets/textures/` tree;
eager resident project texture GPU memory accepted for now (shared residency deferred).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Gate | Assessment |
| --- | --- | --- |
| I. Minimalism | No speculative abstractions; only what the spec requires. | **Pass** — reuses `TextureCompression`, `Texture`, `Assets` loader and existing shader/undo/project machinery. New modules are limited to the texture-library domain model and startup texture store. No residency framework is introduced. |
| II. Fail Loudly | Expected failures use `Result`/diagnostics; broken invariants fail fast. | **Pass** — manifest, path, name, eligibility, missing/unreadable image and upload failures are validated `Result`/diagnostic paths; inconsistent refcounts/ownership remain `failwithf`/`invalidOp`. Startup per-resource image failures are expected and reported, not fatal. |
| III. Spec-First | Feature implemented only under this spec. | **Pass** — plan follows `specs/126-texture-library-surfaces/spec.md`; no painting/blending/grass or residency changes. |
| IV. Data-Oriented Architecture | Records/DUs, structs for hot data, contiguous data. | **Pass** — `TextureResource`/library are immutable map records; resolved entries and bindings are structs; draw-group keys are struct tuples including the resource name; shader uniforms packed into byte arrays. |
| V. Minimise GC Pressure | Hot path avoids allocations. | **Pass** — group keys/lookup and draw path reuse existing struct/lookup patterns; binding lookup is a dictionary lookup by existing string; uniform staging is reused; no per-frame image work. Editing paths are cold. |
| VI. Flat, Guard-First Style | Follow `AGENTS.md` flat guard-first conventions. | **Pass** — new code uses early-return guards, failure arms before success, unified indentation; existing files touched follow their style. |

**Post-Phase 1 re-check**: Pass. No violations require Complexity Tracking. Explicitly not doing a
shared GPU residency abstraction (deferred by spec clarification).

## Project Structure

### Documentation (this feature)

```text
specs/126-texture-library-surfaces/
├── plan.md              # This file
├── research.md          # Phase 0 decisions (D1–D14)
├── data-model.md        # Authored + derived model and transitions
├── quickstart.md        # Build, test and editor acceptance guide
├── contracts/
│   ├── authoring.md     # Format 9, paths, panel editing, eligibility, history, registration
│   ├── rendering.md     # Mapping math, shaders/samplers, group keys, pipelines, fallback
│   └── image-lifecycle.md # Startup source retention, role prep, eager GPU, failures, shutdown
├── checklists/
│   └── requirements.md
└── tasks.md             # Phase 2 output (/speckit-tasks — not created here)
```

### Source Code (repository root)

```text
core/
├── Surface.fs           # Expression.Texture(resource, tileMetres); StaticTexturePbr/Cel;
│                        # validation; helpers; ResolvedEntry.Resource
├── TextureLibrary.fs    # NEW: TextureResource, role map paths, library CRUD/validation,
│                        # rename/rewrite helpers, role→path access
├── ShaderLibrary.fs     # texture techniques in requiredPrograms; texture reference validation;
│                        # definitions using resource; rewrite Texture terminals on rename
├── TextureCompression.fs# MaterialRole.Roughness/Metallic (+ Numeric); unchanged codecs
└── TextureReport.fs     # role rank/name for new roles

render/
├── Texture.fs           # byte-based decode helper for one-read startup; checked texture/sampler
│                        # creation; reuse PreparedTexture/Texture
├── Gpu.fs               # checked staging create/map/submit for upload failures; TexturePbrOpaque/
│                        # TextureCelOpaque cull sets; texture instance layout; create/destroy pipelines
├── SurfaceBinding.fs    # texture uniform push, 5/3 sampler bind, texture pipeline selection

world/
├── Assets.fs            # discoverProjectTextures helper; resolve/validate project texture path;
│                        # separate project representation table/ProjectTextureBytes + acquire/release
│                        # (does not change Loader.Textures/ResidentTextureBytes/asset TextureReport)
├── ProjectTextures.fs   # NEW: startup source snapshot, role preparation/upload, resource
│                        # bindings/availability, diagnostics, ProjectTextures.release
├── SurfaceResolver.fs   # texture technique/resource/tile entry resolution; texture eligibility
├── EnvironmentBatch.fs  # DrawGroup/Resource key; texture lookup + diagnostic fallback in render
├── ShaderUses.fs        # texture reference/eligibility validation across live/registered/edits
└── Project.fs           # format 9 DTOs, Snapshot.Textures, encode/decode/validate/store/poll

state/
├── Command.fs           # SetTextureLibrary, TextureRename undo steps
├── EditorState.fs       # SelectedTexture, name/rename buffers, tile edit
├── GameplayState.fs     # Textures library, ProjectTextures store, setTextureLibrary, external
│                        # reload validation/accept, startup installation
├── Undo.fs              # apply/undo texture steps + binding/state reconciliation
└── SharedState.fs       # (existing asset manager/root used by startup store)

editor/
├── Selection.fs         # texture create/edit/clear/rename/delete paths; shader texture validation
├── TexturePanel.fs      # NEW: Textures docked panel, choosers, uses, status, delete guard
├── SurfaceEditor.fs     # Imported/Texture choice, resource picker, tile metres, Open in Textures
├── ShaderPanel.fs       # texture surface creation/navigation
├── Inspector.fs         # effective definition/texture display and navigation
├── ScenarioPanel.fs     # registration texture checks threaded
├── Editor.fs            # panel submission/name/cycle order, cancel preview gesture
└── ../mcp/Tools.fs      # reuse existing scenario-command validation (no new texture MCP API)

screen/
├── ScreenManager.fs     # apply snapshot textures; open startup ProjectTextures store
├── GameplayScreen.fs    # persist/poll signature updates; pass ProjectTextures store to rendering
└── ../Shell.fs          # call ProjectTextures.release before Assets.release / device teardown

shaders/
├── texture.vert
├── texture-pbr.frag
├── texture-cel.frag
├── common/texture-material.glsl
├── *.spv                # checked-in compiled binaries
└── ../Sugoi.fsproj      # compile includes for new modules in domain order; CopyShaders entries

test/
├── TextureLibraryTests.fs   # NEW: model/name/path/validation/format/undo/validation tests
├── ProjectTextureStoreTests.fs # NEW: startup discovery/source retention/roles/failures
├── existing tests       # update Project.encode/decode/persist signatures, format 9 fixtures,
│                        # Surface/ShaderUses/ScenarioPanel/MCP/rendering tests
└── Sugoi.Tests.fsproj   # compile includes for new tests
```

**Structure Decision**: Add `core/TextureLibrary.fs` immediately after `core/Surface.fs` and before
`core/ShaderLibrary.fs`. `TextureLibrary` owns the resource model and local CRUD/validation only;
`ShaderLibrary` (compiled after it) owns shader-definition texture-reference validation,
definitions-using-resource scanning and reference rewriting, so there is no compile-order cycle.
Add `world/ProjectTextures.fs` after `world/Assets.fs` and before
`world/SurfaceResolver.fs`/`world/EnvironmentBatch.fs`, and `editor/TexturePanel.fs` after
`editor/ShaderPanel.fs` and before `editor/Editor.fs`. Keep existing domain clustering; no new project
or assembly boundary. `surface` stays pure; GPU/store access lives in `ProjectTextures`/`Assets`.

## Delivery order

1. **Model and persistence (no GPU)**: `TextureLibrary` + `Surface` texture expression/techniques,
   `ShaderLibrary` mapping/validation/rewrite, `TextureCompression` roles, format 9 `Project` DTOs
   and `Snapshot`, validation/reference checks, format bump fixtures. Tests for names, paths, tile
   sizes, duplicates, unknown refs, round-trip and unsupported versions.
2. **Resolution and eligibility**: `SurfaceResolver` texture entries/eligibility, `ShaderUses`
   texture validation across live/registered/shared edits, registration/MCP paths. Tests for
   opaque-only static eligibility, inheritance, unknown refs and locations.
3. **Project texture store**: `Assets` discovery/path checks and separate project representation
   table/accounting with acquire+release; `ProjectTextures` startup source snapshot, role preparation
   from retained pixels, eager startup upload, bindings/availability/diagnostics,
   `ProjectTextures.release` wired from `Shell` before `Assets.release`. Tests with stand-in GPU
   bindings for discovery/retention/roles/failures/independence and unchanged existing accounting.
4. **Rendering**: shaders + common material mapping/normal/scalar conventions, `Gpu` texture
   pipelines + cleanup, `SurfaceBinding` texture push/bind/pipeline, `EnvironmentBatch` resource key
   and draw path/fallback. Shader compile and binary checks; rendering contract tests.
5. **Editor and history**: `Command`/`Undo` steps, `EditorState`, `Selection` texture operations,
   `TexturePanel`, `SurfaceEditor`/`ShaderPanel`/`Inspector` controls, panel docking.
   Tests for one-step undo, no-op/idle writes, independent repair, rename/delete guards, registration,
   upload failure preservation and map status.
6. **Startup/external reload integration**: `screen/ScreenManager`/`GameplayState` installation of
   snapshot textures + store; `GameplayScreen` persist/poll signatures; external manifest candidate
   validation, upload/reject semantics and retained overwrite/race policy; shutdown ordering in
   `Shell` (`ProjectTextures.release` before `Assets.release`). End-to-end and acceptance validation
   from `quickstart.md`.

## Complexity Tracking

> Only filled when the Constitution Check has violations that must be justified.

No violations. Scope is constrained to the existing asset, shader, editor and renderer patterns;
shared GPU residency and demand eviction are explicitly deferred rather than introduced.
