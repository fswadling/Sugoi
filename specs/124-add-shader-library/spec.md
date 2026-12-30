# Feature Specification: Project Shader Library

**Feature Branch**: `main` (feature directory `124-add-shader-library`)

**Created**: 2026-12-30

**Status**: Draft

**Input**: Define shaders once at the top level of a Sugoi project. Let props, parts and material slots choose a definition and supply local values. Make the set of programs a project needs discoverable ahead of future shader compilation.

## Clarifications

### Session 2026-12-30

- Q: Should changes to the shared shader library persist immediately, independently of registering a scenario? → A: Yes. Automatically persist committed library edits. Capture local assignments and parameter edits through scenario registration.
- Q: When should a shared shader edit affect its users? → A: Show valid changes immediately, persist each completed edit automatically and use undo for reversal. No separate Apply or Cancel step.
- Q: How should authors preview an unused shader? → A: Assign it to a visible object in the live scene. There is no dedicated preview environment.
- Q: How should shader parameters get their initial values? → A: Definitions supply shared defaults. Assignments inherit subsequent changes unless they explicitly override a value.
- Q: May a material slot override parameters while inheriting the whole object's shader? → A: Yes. The slot follows changes to the whole shader and keeps compatible local overrides without repeating the shader reference.
- Q: Should the set of distinct shader programs be visible to authors in the editor? → A: No. Compute it through an engine-side query; no author-visible program list is required in this release.
- Q: What initial inside direction should a new window fade definition's shared default use? → A: A fixed canonical direction `(0, 0, -1)` until the author edits or flips it.
- Q: When a shared edit is incompatible only with an unloaded target, should it be allowed or refused? → A: Allow it; report the incompatible target when the layout becomes available, while explicit overrides readable from saved data still refuse the edit.
- Q: When switching a shader or clearing a slot's explicit shader selection would remove incompatible overrides, should the Inspector require confirmation? → A: No. Show an inline warning identifying the overrides; the choice commits immediately and undo restores the change and removals together.
- Q: Should PBR be an implicit default? → A: No. Every environment layer and every standalone prop must select a shader definition; environment parts and slots inherit their parent unless overridden. There is no implicit imported PBR default.
- Q: How should large environments avoid per-part shader duplication? → A: Each environment layer explicitly selects a shader that its parts and slots inherit unless they override it; standalone props select explicitly at placement level.
- Q: How should an unselected or unknown shader render? → A: Use an engine-owned conspicuous diagnostic presentation, never an implicit imported PBR fallback.
- Q: How should an external reload handle live references and undo history? → A: Validate against live assignments and registered scenarios; reject reloads that invalidate them and clear undo history and drafts after a successful reload.
- Q: Should continuous parameter drags preview intermediate values? → A: Yes. Render valid intermediate values live for local and shared parameters, then commit one undo step on release.
- Q: Does required-program discovery include base lighting for fade definitions? → A: Yes. A fade definition requires both its window technique and its base-lighting technique because opaque or ineligible submeshes omit the fade.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Share one shader across the school (Priority: P1)

As a scene author, I want every school window to use SchoolGlass while each pane keeps its own inside direction. I can change the lighting for the whole school in one place.

**Why this priority**
This delivers reuse and gives authors a single place to inspect the project's shading choices.

**Independent Test**
Define SchoolGlass once in the manifest. Select it on an environment layer and as the explicit shader of a standalone prop; give two oppositely facing panes explicit local overrides. Change its lighting once, reopen the project and visit both zones.

**Acceptance Scenarios**

1. **Given** three uses of SchoolGlass, **when** I change its lighting from PBR to cel, **then** all three use cel lighting, preserve their local fade directions and leave unrelated glass unchanged.
2. **Given** two copies of a cel-shaded door, **when** I assign SchoolGlass to the glass slot on one copy, **then** only its glass changes. Clearing the slot restores that door's whole assignment. Changing the whole assignment to an imported PBR definition restores the imported appearance.
3. **Given** the reference school, **when** I open the converted project, **then** all 196 window assignments share one definition and match their original targets, directions and fade behaviour.
4. **Given** a project with unused definitions and unloaded zones, **when** I inspect its library, **then** all definitions are available without opening those zones or placing any objects.

---

### User Story 2 - Choose a shader and adjust a placement (Priority: P2)

As a level designer, I want the Inspector to show the effective shader, where it came from and the values I can change locally.

**Why this priority**
Routine placement edits should be safe even when hundreds of objects share a definition.

**Independent Test**
Use a project with a pre-authored library. Assign a shader to a prop and a part, duplicate one, flip the copy's inside direction, then undo, redo, register the scenario and reopen.

**Acceptance Scenarios**

1. **Given** an inherited slot or part, **when** I select it, **then** I see its effective definition and values, the source of inheritance (layer, part/whole or definition default) and a way to set or clear an explicit override.
2. **Given** two uses of SchoolGlass, **when** I flip one direction, **then** only that use changes on the next displayed frame. Undo and redo restore the corresponding appearance.
3. **Given** an opaque frame and blended glass, **when** I assign SchoolGlass to the whole object, **then** only the glass fades. Assigning it directly to the opaque frame is refused with a reason.
4. **Given** an explicit assignment, **when** I duplicate its owner, **then** the copy shares its definition and starts with equal, independently editable local values. The copy preserves which values are inherited.
5. **Given** two assignments inheriting the same direction and one explicitly set to that same value, **when** I change the definition default, **then** only the two inheriting directions change. Resetting the third direction restores inheritance without clearing its shader selection.
6. **Given** a door with two glass slots inheriting SchoolGlass, **when** I flip only the first slot and switch the door to a cel glass definition, **then** both slots use cel lighting. The first keeps its local direction and the second follows the door. Resetting the first direction makes it follow the door again.
7. **Given** an environment layer with Standard selected, **when** a part and a slot inherit it, **then** both report inheritance from the layer; explicitly selecting a different shader on one slot or part changes only that scope and its inheriting children.

---

### User Story 3 - Manage shared definitions safely (Priority: P3)

As a shader author, I want to see who uses a definition before changing it, and to make a variation for one classroom without changing other rooms.

**Why this priority**
Project-wide edits need predictable consequences, including in scenarios the author is not viewing.

**Independent Test**
From the Inspector, open SchoolGlass in the Shaders panel. Duplicate it as ClassroomGlass, assign it to one room, register the scenario, change its lighting, rename it, then attempt to delete it. Check the original, the variation and an unloaded scenario after reopening.

**Acceptance Scenarios**

1. **Given** an empty library, **when** I create a supported composition, **then** it is selectable immediately and survives reopening without registering any scenario, even if unused. I can edit it while unused and see its effect by assigning it to a visible object.
2. **Given** a shared definition, **when** I edit its duplicate, **then** only placements explicitly assigned to the duplicate change.
3. **Given** references in live and saved scenes, **when** I rename the definition, **then** every reference follows the rename and appearance is unchanged. One undo reverses the entire rename.
4. **Given** a definition used only in an unloaded scenario, **when** I try to delete it, **then** the editor identifies the use and refuses deletion. After I remove the last use, deletion succeeds.
5. **Given** a proposed change that would invalidate local parameters, **when** I commit it, **then** the editor identifies affected uses and retains the previous definition and values.
6. **Given** multiple visible uses of SchoolGlass, **when** I switch its lighting to cel, **then** all eligible uses change on the next displayed frame without an Apply step. One undo restores the previous lighting everywhere and persists that reversal.

### Edge Cases

- Two independently named definitions may have identical compositions. Editing one must never change the other.
- An explicit imported PBR slot can override a cel whole. Clearing that slot must restore cel, even though the explicit choice looked like the engine default.
- A temporarily missing or ambiguous part or missing material slot retains its assignment and counts as a use. It resumes automatically once uniquely resolvable.
- A missing definition in a hand-edited manifest is an authoring error. Report the broken reference before replacing the open project. A reload that would invalidate live unregistered references or registered scenario references is rejected as a whole; a successful reload clears editor undo/redo history and active drafts.
- A definition may be unused. A project may begin with an empty library; a layer, prop or overridden scope without a resolved definition is diagnosed and presented with the engine-owned diagnostic material until a definition is created and selected. A validly inherited part or slot is not an invalid selection.
- Registering a scenario validates every live layer/prop mandatory selection and reference before capture; an incomplete or unknown-reference scene is refused without changing the registered scenario or manifest. Temporarily unavailable geometry with valid references remains registrable.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** The project MUST expose one top-level shader library in manifest S-syntax, shared by every scenario and zone. Each definition MUST have a unique nonblank name and a self-contained composition. All definitions MUST be discoverable without loading scene assets.
- **FR-002** Definitions MUST support the four static combinations from Spec 123, pairing imported material with optional window fade and either PBR or cel lighting. Unsupported compositions and references from one definition to another MUST be rejected.
- **FR-003** Every environment layer and every standalone prop MUST select a library definition by name as its shader; there is no implicit imported PBR default. Environment parts and slots MAY inherit from their parent (a part from its layer; a slot from its part, otherwise its layer) or explicitly select a definition. Inline compositions at any of these locations MUST be rejected. A part or slot MUST be able to override individual parameters without naming a shader. An inheriting scope resolves each parameter from the nearest override up the chain (slot override, part override, layer override, definition default), stopping below an explicit shader selection; a scope with an explicit shader uses its own overrides and that definition's defaults independently of its parent, even when the names match.
- **FR-004** Each window fade definition MUST provide an editable default inside direction. A newly created window fade definition starts with the canonical default `(0, 0, -1)` until the author edits or flips it. Defaults and overrides MUST be finite and nonzero. Inherited values MUST track changes at their source. An explicit override MUST remain independent even when equal to the inherited value. The Inspector MUST show the value source and offer a suggested direction, editing, flipping and reset to the inherited value. Editing or flipping an inherited parameter MUST create only a local parameter override, leaving shader selection unchanged. Clearing the last override on an inheriting scope restores full inheritance. Clearing a slot's or part's explicit shader selection returns it to its parent's definition, preserving compatible overrides and removing incompatible ones with the same inline warning; a layer's or standalone prop's selection cannot be cleared. Switching a layer, part or prop shader MUST preserve compatible overrides on inheriting scopes and leave independently selected scopes untouched. Before switching a shader or clearing a part/slot explicit selection, the Inspector MUST identify incompatible overrides that the change will remove with an inline warning; the choice commits immediately without a confirmation step and the change and removals MUST undo together. Fade eligibility is evaluated across the effective assignment scope: a mixed layer/part/prop is eligible when at least one covered submesh supports the fade; only eligible `Gltf.Blend` submeshes receive it while opaque/masked submeshes retain the selected lighting; independently overridden children are excluded from the parent eligibility calculation; an entirely opaque/masked known target rejects a newly introduced fade. Definitions without fade have no parameters in this release.
- **FR-005** The Shaders panel MUST let authors list, create, inspect, edit, duplicate, rename and delete definitions using the existing recursive composition editor. The Inspector MUST offer shader selection, inheritance and override controls, local parameters and direct access to the shared definition. It MUST distinguish shared edits from placement edits. The live scene MUST be the sole shader preview. Editing an unused definition MUST leave the scene unchanged.
- **FR-006** Before a shared edit or deletion, authors MUST be able to identify all uses, including saved scenarios, unloaded layers, unresolved targets and live placements. A rename MUST update all references together. Deletion MUST be refused while any reference remains.
- **FR-007** Shared editing MUST be live, with no separate Apply or Cancel step. Each valid change MUST update every visible use by the next displayed frame and every other use when next shown. A local edit MUST affect only its assignment and scopes inheriting from it. A shared change that invalidates explicit overrides or a known target MUST be refused as a whole. Compatibility with a target whose layout is not currently loaded MUST be validated when that layout becomes available rather than refusing the edit. Authors can duplicate and reassign to make an incompatible variation.
- **FR-008** Each committed library or assignment edit MUST undo and redo as one action, including reference changes and local values. A discrete choice MUST commit immediately. During a continuous gesture, valid intermediate parameter values for both local and shared edits MUST update every visible affected use on the next displayed frame as the control moves, without creating history or persisting until release. Completing the gesture MUST create one undo step and follow the persistence rules in FR-009; undo MUST restore the original appearance. Invalid edits MUST leave the scene, library and history unchanged. Duplicated placements MUST retain shared references and independent parameter values.
- **FR-009** Each committed library edit, including undo and redo, MUST persist automatically without scenario registration. A rename MUST persist updated references in all registered scenarios together with the definition. Local shader assignments (including layer selections), slot/part overrides and parameter edits MUST enter the project only when the author registers the scene as a scenario. Registering MUST validate all mandatory layer/standalone-prop selections and references across the live scene through both editor and tool paths, refuse invalid registration without changing the registered scenario or manifest, and still allow registrable valid references whose target geometry is temporarily unavailable. Neither a library edit nor registration may capture unrelated scene changes in other scenarios. The manifest MUST preserve the distinction between omitted and explicit values and allow a part or slot to store overrides without a shader name. Convert all 196 existing window directions to explicit overrides in the bundled project, select an explicit ordinary definition for every environment layer and standalone prop, and keep ordinary environment parts inheriting their layer. Earlier formats require no compatibility support. External reload MUST be atomic: read, decode and validate against registered scenarios and live assignments (references, overrides and known targets) before accepting; reject changes that would invalidate either without advancing persistence tracking or overwriting the external file, and on acceptance replace library/scenarios, refresh live uses and clear undo/redo history and active drafts.
- **FR-010** Invalid definitions, duplicate names, unknown references, invalid parameters, an unresolvable shader selection and incompatible targets MUST produce actionable diagnostics. Identify the definition and reason, plus scenario, zone, owner, Whole or slot and expression path where applicable. A layer or standalone prop with no selection, or a part/slot whose inheritance chain resolves no valid definition, or an unknown reference MUST render a conspicuous engine-owned diagnostic presentation in the editor and MUST NOT fall back to an implicit imported PBR appearance; an unselected part or slot with a valid parent inherits normally. Invalid project data MUST leave the open project intact. Temporarily unavailable targets MUST retain their references, report resolution failures when the layout is available and recover when valid again.
- **FR-011** Assignment eligibility, mixed-material fading, transparency order, actor appearance and existing window behaviour MUST remain consistent with [Spec 123](../123-compose-surface-shading/spec.md). Camera movement, layer streaming and scenario changes MUST preserve local values and sharing.
- **FR-012** The set of distinct shading behaviours required by the library MUST be determinable from its compositions alone through an engine-side query; no author-visible program list is required in this release. Each definition contributes every technique its composition can resolve to, including the base-lighting technique retained when a fade is omitted on an ineligible submesh (a PBR fade requires both window-PBR and PBR; a cel fade requires both window-cel and cel). Renaming, duplicating an identical definition, adding placements, changing a default, flipping a direction or changing the camera MUST leave that set unchanged. Selecting or editing a supported shader MUST work without a manual build or restart.

### Key Entities

- **Shader library** — The project's complete collection of named shading choices.
- **Shader definition** — A named composition with a shared default for each supported parameter.
- **Shader assignment** — A shader choice and optional local parameter overrides on an environment layer, standalone prop, part or slot. Parts and slots can inherit their parent shader while supplying only overrides.
- **Shader program** — The executable shading behaviour used to display a composition. Separate named definitions can share the same behaviour while remaining independently editable.
- **Diagnostic presentation** — A fixed engine-owned conspicuous material for unselected or unknown shader references; independent of the project library and never selectable as a definition.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** One SchoolGlass definition serves all 196 reference assignments across four layers. Every target and direction matches the [reference inventory](../../test/fixtures/midori-fades.txt). Matched near, transition, far and interior views retain the original fade and frame appearance.
- **SC-002** One lighting edit changes all 196 uses on display or next load with zero unrelated changes. Flipping a single pane changes exactly one assignment. Undo and redo restore both operations exactly. After registration and reopening, changing a shared default updates both inheriting assignments in Story 2 and leaves the explicit override unchanged. Resetting that override makes all three follow the next change. Changing the SchoolGlass default leaves all 196 converted directions intact.
- **SC-003** In a project spanning two scenarios and two zones, a rename leaves zero stale references. A referenced deletion, duplicate name, unknown reference, invalid direction and incompatible edit each identify the cause and cause zero partial changes. Registering an incomplete scene (missing mandatory layer/prop selection or unknown reference) is refused without changing the registered scenario or manifest, while a scene with valid references to temporarily unavailable geometry remains registrable.
- **SC-004** After registration and two reopen cycles, all four supported combinations, explicit and inherited choices, local values and unused definitions match the authored project. A missing target restored between cycles recovers without reassignment. In a separate check, edit shared lighting and flip one pane without registering again. On reopening, the new lighting applies and the pane retains its last registered direction.
- **SC-005** An author can create a variation and assign it to one door slot, verify that changing the whole shader leaves the explicitly selected slot independent, then clear that slot selection to return it to the whole shader with compatible overrides preserved and incompatible ones identified/removed. Separately, a parameter-only slot override follows compatible whole-shader changes while retaining its direction until reset to complete inheritance. Both workflows and undo/redo work entirely in the editor, with no manual manifest edits, build or restart, and survive registration/reopening.
- **SC-006** A library containing all four combinations still requires exactly four distinct static shading behaviours after duplicating every definition and assigning them to 196 placements with differing directions. A library containing only a fading definition requires both its window technique and its base-lighting technique.

## Assumptions

- This feature replaces Spec 123's inline placement authoring. It depends on that feature's existing shading choices, validation, Inspector and rendering behaviour. Actor-specific face and outline controls stay unchanged.
- Names are case-sensitive after trimming surrounding whitespace. There is no built-in shader definition or implicit fallback; imported PBR is an ordinary library definition selected at the environment layer or standalone prop. The editor maintains references on rename. Authors editing the manifest directly must update references together.
- Inside direction is the only parameter in scope and may be overridden at layer, part/whole and slot scopes. Custom parameter declarations and references between definitions are deferred.
- Runtime compilation, shader source generation, compilation caches, new shader effects, painted layers and splat maps are separate work. This feature uses the shading behaviours already available in Sugoi, plus one fixed engine-owned diagnostic presentation for missing/invalid shader references.
