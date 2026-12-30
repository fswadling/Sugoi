# Implementation Plan: Composable Surfaces and Lighting

**Branch**: `main` | **Spec Kit feature**: `123-compose-surface-shading` | **Date**: 2026-12-30 | **Spec**: [spec.md](spec.md)

**Input**: `specs/123-compose-surface-shading/spec.md`, including all five clarifications.

## Summary

Authors edit one inline surface expression per object or material slot. Resolve that expression when the placement attaches or changes. The batcher consumes the resulting binding and instance values. Shared lighting functions let a static desk use the same cel bands as an actor, and the same window modifier can run before either PBR or cel lighting.

The first release accepts Imported and WindowFade(Imported). Keep the editor recursive and the supported combinations explicit. Preserve Midori School through a direct format 6 update. Retire pane selection as a separate authoring path.

## Technical Context

| Area | Choice |
|---|---|
| Language/version | F# targeting .NET 10, GLSL 450 compiled to SPIR-V with glslc |
| Dependencies | Existing SDL3-CS 3.4.14.1, Prime 11.5.2, Dear ImGui through cimgui, System.Numerics. No new packages. |
| Storage | Current-format project.manifest and existing glTF/IQM assets. Checked-in shader binaries copied by Sugoi.fsproj. |
| Testing | xUnit in test/Sugoi.Tests.fsproj, shader compilation and interface checks, matched desktop editor/play comparisons |
| Target / project type | Sugoi desktop engine and embedded editor, Linux checkout with SDL GPU |
| Performance goals | Zero added allocations in 600 warmed camera frames, no idle staging or uploads, no pose-driven expression resolution |
| Constraints | Retain alpha, mirrored culling, global glass order, actor animation and existing asset lifetime. Inline definitions only. No legacy reader. |
| Scale | Four static compositions, 18 static pipeline variants, existing actor passes and 196 example fade entries. No painted layers, new effects, shader generator or node graph. |

## Constitution Check

Constitution 1.3.0. Both gates concern the design. Implementation evidence is required later.

| Principle | Before research | After design |
|---|---|---|
| I Minimalism | Pass. Only approved combinations. | Pass. Closed techniques, reused upload path and actor passes. |
| II Fail loudly | Pass. Invalid assignments are visible. | Pass. Structural errors fail validation, unresolved targets persist with diagnostics, impossible internal combinations fail fast. |
| III Spec first | Pass. Active spec and clarifications present. | Pass. Contracts trace to FR and SC identifiers. No implementation in this phase. |
| IV Data oriented | Pass. Separate authoring from rendering. | Pass. Flat resolved slices and struct draw keys. |
| V Minimise GC | Pass. Existing allocation budget retained. | Pass. Cached resolution, reusable scratch storage and explicit regression checks. |
| VI Guard first | Pass. AGENTS.md applies. | Pass. Validate before mutation, keep failure arms first and happy paths flat. |

Narrative governance is unaffected. Project persistence tests must preserve existing scenarios and cues. No constitutional exceptions.

## Project Structure

### Documentation (this feature)

- [Research](research.md) records Phase 0 decisions and rejected alternatives.
- [Data model](data-model.md) defines ownership, equality and transitions.
- [Authoring contract](contracts/authoring.md) defines S-syntax, Inspector behaviour and history.
- [Rendering contract](contracts/rendering.md) defines shader interfaces, resource lifetime and draw invariants.
- [Quickstart](quickstart.md) specifies headless and manual acceptance checks.

### Source Code (repository root)

| Area | Planned work |
|---|---|
| core/Surface.fs (new) | Pure expression, assignments, validation and compact technique identifiers. Compile before render/Gpu.fs. |
| render/Gpu.fs, InstanceBuffer.fs | Pipeline construction, selection tables, shared layout constants and teardown. Keep low-level descriptions independent of Texture.Material. |
| render/SurfaceBinding.fs (new), StaticMesh.fs, Mesh.fs | Place binder after Texture.fs and required lighting types. Separate static uniforms and sampler binding from geometry submission. Preserve lean actor bindings. |
| shaders/ and Sugoi.fsproj | Shared GLSL includes, explicit entry points and corresponding binaries. Set F# compile order and extend CopyShaders. |
| world/EnvironmentRender.fs, Entity.fs, EnvironmentLayer.fs | Per-placement resolved values, authored ownership and part matching. Preserve direction proposal and CPU reference math. |
| world/SurfaceResolver.fs (new), EnvironmentBatch.fs, Zone.fs | Compile resolver after EnvironmentLayer and before batch. Populate render slices in Zone lifecycle paths. Update registration, counts, staging, ordering and invalidation together. |
| world/ActorRender.fs, screen/GameplayScreen.fs | Supply actor defaults and existing face context. Keep existing submission order. |
| world/Project.fs, ZoneTemplate.fs, project.manifest | Version 6 storage, linked part retention, example conversion and scenario capture. |
| state/Command.fs, editor/Selection.fs, editor/Inspector.fs | History, safe commit, scope-aware recursive editing and feedback. |
| test/ and docs/ | Update fixtures and affected suites. Add new test files in project order. Update ARCHITECTURE, EDITOR_DESIGN, PROJECT_STRUCTURE and RENDERING_NOTES. |

**Structure decision.** Keep the existing dependency direction. Core values know nothing about GPU handles. World resolution knows placement and resident submeshes. Render binding knows only the resulting technique and supplied resources. Shared shader functions have no editor dependencies.

## Delivery sequence

1. **Capture evidence.** Establish the baseline before changing shaders or manifest. Record example keys and directions, matched views, diagnostics and current test results. Use these as acceptance fixtures for Story 1.
2. **Define the expression and ownership.** Test valid and invalid shapes, whole/slot precedence, effective selection for mixed materials and actor defaults. Prepare the format change and example conversion together. Preserve current actor and static outputs during extraction.
3. **Extract shared shading.** Move lighting and fade math into includes, add the static combinations and verify host layouts. Exercise the actor body, face and outline separately. Refactor static binding and resource cleanup without changing pass order.
4. **Switch the data path end to end.** Connect version 6 data, attachment and edit resolution, registry equality, staging and draw dispatch in one coordinated cutover. Replace pane-specific fields and authoring commands. Update affected tests and sample data in the same change. Verify all four combinations, no stale bindings and the warmed performance budget.
5. **Finish the authoring workflow.** Exercise both scopes through the recursive Inspector, undo, redo, invalid edits and persistence. Validate linked and editable parts plus standalone props. Run the quickstart, document visual differences and resolve any regression before convergence.

The next Spec Kit phase decomposes these dependencies into tasks. No transition release or dual-format support is required.

## Complexity Tracking

No violations. The existing 48-byte optional payload remains in every static instance for this release. This preserves one staging layout and transparent reorder path. Splitting streams is deferred. Source material renumbering and additional draw runs for interleaved techniques are explicit trade-offs in the contracts and research.
