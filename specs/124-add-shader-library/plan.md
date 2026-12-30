# Implementation Plan: Project Shader Library

**Branch**: `main` (feature directory `124-add-shader-library`) | **Date**: 2026-12-30 | **Spec**: [spec.md](spec.md)

**Input**: `specs/124-add-shader-library/spec.md`, including its clarification decisions.

## Summary

Promote the compositions introduced by Spec 123 into one project-level shader library: named definitions at the top of `project.manifest`, shared by every scenario and zone. Each environment layer and standalone prop selects a definition by name; environment parts inherit their layer unless overridden, and material slots inherit their parent unless overridden or carrying only local parameter overrides. Definitions carry the shared inside-direction default for window fades. Local selections and parameter overrides enter the project on scenario registration only after mandatory selections and references validate (through both editor and MCP paths); valid references to temporarily unavailable geometry remain registrable. Library edits persist immediately and rename updates all references across live scenes and registered scenarios. External reload is atomic: validate against live and saved references before accepting, reject incompatible changes without advancing persistence tracking or overwriting the external file, and clear stale undo history on success.

The resolver keeps its placement-owned slice and technique pipeline. It resolves layer → part → slot definition inheritance plus nearest parameter overrides before selecting the same static pipelines as Spec 123. Fade eligibility is evaluated across the effective assignment scope: mixed scopes need at least one covered blended submesh, only eligible submeshes fade, opaque/masked submeshes retain lighting, independently overridden children are excluded from parent eligibility, and entirely opaque known scopes reject new fades. Unresolvable selections render an engine-owned conspicuous diagnostic presentation (never an implicit PBR fallback); validly inheriting parts/slots are not diagnostic states. The library exposes a pure engine-side query for every distinct technique its compositions can resolve to, including base-lighting techniques retained when fades are omitted on ineligible submeshes. No runtime shader compilation, new project shader effects or actor-authoring changes are introduced.

## Technical Context

| Area | Choice |
|---|---|
| Language/version | F# targeting .NET 10 |
| Primary dependencies | Existing Prime (ordered maps/persistence), SDL3-CS, Dear ImGui through cimgui, System.Numerics. No new packages. |
| Storage | `project.manifest` format 7 with a top-level shader library plus the existing scenario library. Existing glTF/IQM assets and checked-in SPIR-V binaries unchanged. |
| Testing | xUnit in `test/Sugoi.Tests.fsproj`; headless project/zone/selection/resolver tests plus manual editor/visual checks. |
| Target Platform | Sugoi desktop engine and embedded editor, Linux checkout with SDL3 GPU. |
| Project Type | Desktop application/engine with an embedded editor. |
| Performance Goals | Preserve Spec 123's zero added allocations in 600 warmed camera frames and no authoring work on camera movement; a committed or intermediate local/shared edit refreshes affected uses by the next displayed frame and otherwise leaves poses/camera paths alone. |
| Constraints | Every environment layer and standalone prop selects a definition; parts/slots inherit unless overridden; no implicit PBR default. Inline compositions are rejected. Local edits persist only on scenario registration after validating mandatory selections/references; library edits persist immediately. One undo step per committed edit, including cross-scenario rename; external reload is atomic and rejects live/registered invalidation without advancing persistence tracking or overwriting the external file, clearing stale history on success. Existing glass ordering, eligibility, actors and rendering behaviour stay as Spec 123; unresolvable references use an engine-owned diagnostic presentation. |
| Scale | The bundled reference has 196 window overrides across four layers and 4,518 environment parts; layer-level selection keeps ordinary parts inherited rather than duplicating selections. Libraries may contain unused definitions, all four static combinations and placements distributed across scenarios/zones. |

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Before research | After design |
|---|---|---|
| I Minimalism | Pass. Named definitions plus references and one parameter override; no parameter language or graph editor. | Pass. A `ShaderLibrary` value and per-scope `(Shader option, Inside override option)`; one shared recursive composition editor; no runtime compilation. |
| II Fail Loudly | Pass. Missing/duplicate definitions, unknown references, invalid overrides and invalid targets are errors. | Pass. Structural validation rejects malformed libraries/projects whole; unresolved targets keep references and report; impossible internal combinations fail fast. |
| III Spec First | Pass. Active feature artifacts and clarifications exist before code. | Pass. Contracts trace to FR/SC identifiers; no implementation outside this plan. |
| IV Data-Oriented Architecture | Pass. Persistent library values, maps by name, plain assignment records. | Pass. Definitions and libraries are immutable records/maps; resolved slices remain structs in arrays; no hidden lookup caches in authored values. |
| V Minimise GC Pressure | Pass. Resolution stays cached per placement; library/program queries run off the frame path. | Pass. Library edits invalidate only affected placements; unchanged camera/pose paths keep the existing cached-slice path. |
| VI Flat, Guard-First Style | Pass. AGENTS.md conventions apply. | Pass. Validation and commit paths use guards, bind before match, failure arms first and flat continuations. |

Narrative governance is unaffected. Project persistence must preserve existing scenarios and cues. No constitutional exceptions.

## Project Structure

### Documentation (this feature)

```text
specs/124-add-shader-library/
├── plan.md              # This file
├── research.md          # Phase 0 decisions
├── data-model.md        # Phase 1 entity/ownership model
├── quickstart.md        # Headless and manual validation guide
├── contracts/
│   ├── authoring.md     # Manifest, library, Inspector and Shaders contracts
│   └── rendering.md     # Resolution, program-set and draw invariants
└── tasks.md             # Phase 2 output (/speckit-tasks - not created here)
```

### Source Code (repository root)

| Area | Planned work |
|---|---|
| `core/Surface.fs` | Keep expression/composition/technique values and validation; replace inline authored assignments with shader references plus parameter overrides; add parameter substitution and expression diagnosis helpers. |
| `core/ShaderLibrary.fs` (new) | Shader definitions, ordered library value, validation, add/duplicate/rename/edit/remove, reference transform helpers, assignment-to-composition resolution, and pure required-shader-program query. Compiled after `core/Surface.fs` and before `world/`. |
| `world/Entity.fs`, `EnvironmentLayer.fs`, `EnvironmentRender.fs` | Layer-owned shader selection plus part/slot assignment storage carrying library names and overrides; layer/part validation and diagnostics use the library; resolved slices remain placement-owned. |
| `world/SurfaceResolver.fs`, `render/Gpu.fs`, `render/SurfaceBinding.fs`, `render/StaticMesh.fs` | Resolve layer/part/slot definition and parameter chains, validate layer-scope fade eligibility/targets, and build slices; add the engine-owned diagnostic technique/material presentation for unresolvable-after-inheritance or unknown references using the existing static pipeline with a fixed material override. |
| `world/ShaderUses.fs` (new) | Reference/use discovery across live zones and registered scenarios (including unresolved/unloaded targets), reference rewriting on rename, and diagnostics context. Compiled after `Zone`/`ScenarioZone`/`ScenarioRegistry` as required. |
| `world/Zone.fs` | Thread the library and use context at attachment/edit/reload; refresh affected slices/batches on library changes and renames; preserve unresolved references across streaming/lifecycle. |
| `world/Project.fs`, `world/ZoneTemplate.fs`, `project.manifest` | Format 7 codec with top-level library, layer shader selection and reference-based part/slot/prop assignments; store/persist library independently of local scene edits; atomic load/reload validation against live and registered references before advancing persistence tracking; clear stale undo history on successful reload; convert the bundled example using layer-level ordinary selection plus 196 explicit glass overrides. |
| `state/Command.fs`, `state/Undo.fs`, `state/GameplayState.fs`, `state/EditorState.fs` | Authoritative library in gameplay state; state-level library commands (including atomic rename/reference updates and local edits); undo/redo; library-vs-scenario persistence; editor selection/drafts for shader editing. |
| `editor/Selection.fs`, `editor/Inspector.fs`, `editor/SurfaceEditor.fs` (new), `editor/ShaderPanel.fs` (new), `editor/ScenarioPanel.fs`, `mcp/Tools.fs`, `editor/Editor.fs` | Shared commit/validation paths; recursive composition editor extracted from the Inspector into `editor/SurfaceEditor.fs` (registered in `Sugoi.fsproj`) for both Inspector placement editing and Shaders panel definition editing; inheritance/override controls, inline incompatible-override warning, definition access, usage list, scenario-registration validation through editor and MCP paths and panel wiring. |
| `screen/GameplayScreen.fs`, `mcp/Tools.fs` | Persist library/scenario changes and reload library changes; update tools that decode scenario contents or inspect staged data if library references are needed. |
| `test/`, `docs/` | Update/add library, assignment, conversion, resolver, lifecycle, undo/persistence and editor-logic tests; update ARCHITECTURE, PROJECT_STRUCTURE, EDITOR_DESIGN and RENDERING_NOTES. |

**Structure decision.** Preserve the dependency direction from Spec 123: `core/Surface.fs` owns authored value syntax and validation; `core/ShaderLibrary.fs` owns named definitions and reference resolution; `world` owns placements, zones, scenario storage and uses; `render` consumes only resolved techniques/instance data; `editor` owns interaction and undo. No renderer, shader or asset module learns about the editor or project library structure.

## Delivery sequence

1. **Model the library, layer inheritance and assignments.** Replace inline assignment compositions with named references and overrides on layers, props, parts and slots; implement pure definition/library validation, resolution, duplicate/rename/reference rewriting, base+window required-program query and the engine diagnostic technique. Keep Spec 123's existing shader binaries and pipelines.
2. **Convert persistence and scene data.** Move `project.manifest` to format 7 with a top-level library, explicit layer/standalone-prop selections, explicit 196 window overrides and an ordinary imported-PBR definition; implement separate library and scenario persistence paths, atomic live/registered reload validation with tracker advancement only on acceptance, stale-history clearing and registration validation through editor/MCP paths.
3. **Wire resolution, uses and lifecycle.** Thread the library through zone attachment, edits, streaming and undo; invalidate/re-resolve affected placements (including layer-inheriting parts) on library changes; implement use discovery across live zones and saved scenarios, layer-scope eligibility evaluation, and deletion refusal/rename rewriting including unresolved targets; implement transient drag preview through the same resolved-slice path.
4. **Build the authoring surface.** Extract the recursive composition editor into `editor/SurfaceEditor.fs`; add the Shaders panel for library CRUD, usage inspection and default parameters; update the Inspector for layer/part/prop shader selection, inheritance/override controls, inline warnings, live parameter preview and local parameter editing.
5. **Validate.** Run headless suites for layer/part/slot inheritance, the four combinations, required-program derivation (including fading-only libraries), rename/delete/uses, persistence/reload conflicts, undo history clearing, intermediate drag rendering, missing-shader presentation and allocation/camera regressions; execute the manual quickstart checks for live edits and editor workflows.

## Complexity Tracking

No constitutional violations. The deliberate trade-off is explicit shader ownership at environment-layer and standalone-prop scope with part/slot inheritance, so the bundled conversion adds one ordinary selection per layer rather than 4,518 per-part selections while retaining no implicit PBR default. Definition edits remain cold-path scans over uses; per-frame rendering stays on the cached resolved slice, with transient drag previews updating affected slices through the same path. The fixed engine-owned diagnostic presentation is an error mode, not a project shader definition or compiled-library program.
