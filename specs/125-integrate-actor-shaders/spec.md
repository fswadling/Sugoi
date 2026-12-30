# Feature Specification — Actors in the project shader library

**Feature branch** `main` · **Feature directory** `125-integrate-actor-shaders`

**Created** 2026-12-30 · **Status** Draft

**Input** Bring actors into the existing shader system. Make face lighting and outlines independently selectable on shared cel definitions, preserving today's actor appearance by default.

## Clarifications

### Session 2026-12-30

- Q: Which shader should a newly placed actor receive when multiple definitions are compatible? → A: Use the project's designated default actor shader and store an explicit reference on each new actor.
- Q: What happens when an actor is placed without a designated default or an explicit choice? → A: Allow placement with the diagnostic material and require a valid assignment before scenario registration.
- Q: What happens to actor settings when an eligible cel definition becomes PBR or gains window fading? → A: For an otherwise valid change, warn inline before removing the settings. One undo restores both settings and the original composition.
- Q: What actor shader operations should MCP support? → A: List compatible definitions, choose a shader when spawning, inspect the current assignment and reassign an existing actor. Library management stays outside MCP for this feature.

## User Scenarios & Testing

### User Story 1 — Give a placed actor a named shader (P1)

As a scene author, I want to choose an actor's appearance from the same project library I already use for scenery. I need to see the result on the moving actor and keep that choice when I reopen the scene.

**Why this priority** An actor must have an authored reference before the library can reliably describe or manage its appearance.

**Independent test** Place an actor, choose a cel definition, duplicate the actor, then assign a second compatible definition to the copy. Register, reopen and inspect both actors.

**Acceptance scenarios**

1. **Given** the bundled project, **when** I place an actor, **then** its Inspector names a library definition and it has the established cel bands, face response, cutouts and outline.
2. **Given** two actors from one asset, **when** I change the copy's selection, **then** only that placement changes reference. Undo and redo each restore the expected selection in one step.
3. **Given** those actors, **when** I register and reopen the scenario or leave and re-enter the zone, **then** each actor still resolves its own named selection and appearance.
4. **Given** a project with no designated default, even if one compatible definition exists, **when** I place an actor without choosing a shader, **then** the actor displays the diagnostic material and registration is refused until I assign a compatible shader.
5. **Given** two compatible definitions A and B, **when** I place an actor with A as the project default, switch the default to B and place another actor, **then** the first retains A and the second explicitly references B. Duplicating the first still gives the copy A.
6. **Given** default A and compatible alternative B, **when** I list compatible definitions through MCP, spawn an actor with B and inspect it, **then** I see B assigned. Reassigning it to A changes only that actor. An invalid explicit choice fails without creating or modifying an actor.

### User Story 2 — Adjust face lighting and outlines in the live scene (P1)

As an artist, I want to switch off either treatment on a shared cel definition while watching actors move. I can duplicate the definition and reassign one actor to try a variation.

**Why this priority** These controls make the library useful for changing character art direction while preserving animation and established defaults.

**Independent test** Use two animated actors sharing a definition, a third with a separate definition and a static cel prop. Exercise all four combinations under a changing sun direction.

**Acceptance scenarios**

1. **Given** the default actor appearance, **when** I turn off face lighting, **then** the face uses the same scene-light bands as the body. The outline and expression stay intact.
2. **Given** either face setting, **when** I turn off outlines, **then** the silhouette line disappears and the visible body, face, hair and eye cutouts remain correct.
3. **Given** a playing clip and a changing expression, **when** I toggle either control, **then** both sharing actors update on the next displayed frame without restarting the clip or resetting the expression. The third actor and the prop retain their appearances.
4. **Given** a variation on one actor, **when** I undo a shared edit and then redo it, **then** the same affected actors change together and their individual selections are preserved.

### User Story 3 — Manage references safely across the project (P2)

As a project author, I want to find every actor that depends on a shader before editing it, including actors in scenarios I have not opened.

**Why this priority** A shared change can affect scenes outside the author's current view.

**Independent test** Use one definition across two scenarios and two zones, leave one scenario unloaded, and exercise rename, deletion, an incompatible edit and external reload.

**Acceptance scenarios**

1. **Given** a selected actor, **when** I open its definition, **then** the Shaders tab focuses it and identifies live and saved actor uses alongside any scenery uses.
2. **Given** a definition used only by a saved actor, **when** I rename it, **then** the saved reference follows. Deleting it or changing it to an unsupported appearance is refused with the affected actor identified.
3. **Given** an unregistered actor, **when** I reload an external manifest that would break its selection, **then** the open project and undo history remain intact and the external file is left untouched.
4. **Given** an unused compatible definition, **when** I inspect the project's required shading behaviours before opening any scene, **then** the actor requirements are already discoverable.
5. **Given** a cel definition with face lighting off and outlines on, no actor uses and no default designation, **when** I switch to PBR or add window fading, **then** I see an inline warning identifying the settings to be removed. The change removes both settings immediately. One undo restores cel with face lighting off and outlines on.

### Edge Cases

- An actor with no recognised face region uses ordinary body lighting everywhere. Its outline setting still applies.
- A vertical sun or a face pointing straight up or down retains the established face-light fallback when enabled.
- A definition may be shared by actors and static scenery. Switching an actor treatment has no visible effect on the scenery. Converting that definition to a window fade or PBR must be refused while an actor references it.
- A hidden actor or one in another zone picks up the latest shared values when next visible. Two definitions with identical current values remain independently editable.
- Actor names may repeat. Usage descriptions and errors must distinguish placements within the same zone.
- An empty library and an absent default are valid. A designated default naming a missing or incompatible definition is invalid. Renaming the bundled definition must not break actor creation or introduce a dependency on its original name.

## Requirements

### Functional Requirements

- **FR-001** Each registered actor placement MUST reference exactly one named definition in the existing top-level project shader library. The project manifest and scenario fragments MUST express that reference in S-syntax. Actors sharing an asset may select different definitions. Inline actor compositions and implicit renderer-owned selections are invalid.
- **FR-002** The Shaders panel and manifest MUST expose two independent on/off choices on imported cel definitions without a window fade. Face lighting and outlines both default to enabled for actors, including when those choices are omitted. Explicit off values MUST survive save and reload. Static cel surfaces MUST retain their existing appearance for all four combinations.
- **FR-003** The bundled project MUST designate a compatible cel definition with the established actor appearance as its default actor shader. Authors MUST be able to set the project default in the Shaders panel and persist it by name in the project manifest. New actors created through the editor or authoring tools without an explicit selection MUST receive an explicit reference to the designated default when set. Changing the default MUST leave existing placements, duplicates and saved actors unchanged. Without a designated default or an explicit choice, placement MUST succeed with no assignment and show the engine's diagnostic material, even if exactly one compatible definition exists. The actor MUST remain editable and scene registration MUST fail until every actor has a valid assignment. Setting a default later MUST leave unresolved actors unassigned.
- **FR-004** The actor Inspector MUST show the selected definition, effective face and outline settings, compatible alternatives and a direct action to open and focus that shared definition. It MUST distinguish assigning this placement from editing all uses. Duplicating a placement MUST retain its reference. Duplicating a definition MUST copy both choices without moving existing uses.
- **FR-005** Enabled face lighting MUST preserve the existing directional response on face regions. Disabled face lighting MUST apply ordinary cel body lighting to those regions. Outline visibility MUST be independent of face lighting and follow the posed silhouette and material cutouts when enabled. Both settings MUST preserve animation, expression blending, actor transforms, physics, selection and existing transparency ordering.
- **FR-006** Valid changes MUST appear in the live scene by the next displayed frame without a separate apply step, manual build or restart. Unused definitions MUST leave the scene unchanged. Each assignment or shared change MUST be one undoable and redoable action. Idle frames and rejected edits MUST create no history or writes.
- **FR-007** Actor references MUST participate in usage listings, rename, deletion protection and validation across all live zones and registered scenarios, including unloaded content. Usage entries MUST identify live or saved origin, scenario where applicable, zone and actor. Rename MUST update all references atomically. A referenced definition cannot be deleted.
- **FR-008** Only imported cel without window fade is compatible with actors in this increment. Unsupported assignments, incompatible shared changes, actor settings on unsupported compositions and broken references MUST produce actionable errors. Validate all affected references before accepting a change. An edit that would invalidate even one use, including the project default, MUST leave every use and the library unchanged. For an otherwise valid switch from eligible cel to PBR or window fading, the editor MUST warn inline before the choice and remove both actor settings in the same undoable change. Undo MUST restore their previous values and the original composition together. A later switch back to eligible cel starts with both settings enabled. Invalid manifest input MUST be rejected without automatic removal.
- **FR-009** Shared changes and renames MUST persist automatically under the existing library rules. Local actor assignments MUST enter saved scenarios only on registration. Editor and tool registration MUST enforce the same rules. External reload MUST validate saved and live uses atomically, preserve the current project on failure, and refresh affected actors and clear obsolete history and drafts on success. Loading, duplicating, restoring and switching scenes MUST preserve references.
- **FR-010** Required-program discovery MUST cover every supported geometry for each definition, including unused definitions, without loading assets or enumerating placements. An eligible cel definition contributes static cel and animated actor cel, plus actor outline when enabled. Face lighting changes the actor's light response within cel. An outline is required if any eligible definition enables it. Preserve the existing static and window requirements. Names, duplicate equivalent definitions, camera state and placement count MUST leave the distinct set unchanged.
- **FR-011** MCP MUST let authors list compatible definitions, supply an optional shader name when spawning an actor, inspect an actor's current shader name or unassigned state, and assign a compatible definition to an existing actor. An explicit choice takes precedence over the default. An omitted choice follows FR-003. An unknown or incompatible explicit choice MUST fail without falling back to the default, changing the scene or adding history. Spawning with a shader MUST be one undoable action. Reassignment follows the same validation, undo and registration rules as the Inspector. MCP management of definitions and the project default is outside this feature.

### Key Entities

- **Shared cel definition** — A named project appearance with independent actor face-lighting and outline choices.
- **Default actor shader** — The project's named choice for new actors. Renaming its definition updates this reference atomically. The designation counts as a use for validation and deletion protection.
- **Actor shader assignment** — One placement's reference to a shared definition. The actor retains its own animation and expression state.
- **Shader use** — A live or saved placement that depends on a definition and must participate in project-wide edits.

## Success Criteria

### Measurable Outcomes

- **SC-001** Two placements of one actor asset retain distinct selections through registration, reopening, zone changes and undo/redo, with zero changes to the source asset.
- **SC-002** All four face-lighting and outline combinations produce the specified results. With both enabled, front, side, back and vertical-sun comparisons match the existing actor appearance at equivalent poses, including hair and eye cutouts.
- **SC-003** In a scene with two sharing actors, one independently assigned actor and one static prop, each toggle updates exactly the two sharing actors by the next displayed frame. No clip, expression or pose resets occur.
- **SC-004** Across two scenarios and two zones, all expected actor references are identifiable. Rename leaves zero stale references. Deletion, incompatible edits and invalid reloads produce zero partial changes. A local reassignment remains absent from disk until registration.
- **SC-005** An empty library, a static-only library, cel with outlines off, cel with outlines on and mixed definitions each report exactly the expected distinct shading behaviours before any scene opens and after placements change.
- **SC-006** An author can go from a selected actor to its shared definition, change either setting and undo it without leaving the scene. Four idle frames following each operation produce no additional history entries or saves.
- **SC-007** With two compatible definitions and one incompatible definition, MCP lists exactly the two compatible choices. The assigned name or unassigned state matches the Inspector after spawning, reassignment and undo. Rejected choices leave actor count, assignments and undo depth unchanged.

## Assumptions

- This extends [Spec 123](../123-compose-surface-shading/spec.md) and [Spec 124](../124-add-shader-library/spec.md). It retains one project library and the existing separation between local registration and automatic library persistence.
- The first increment uses whole-actor assignments and shared switches. Per-material actor assignments, per-actor parameter overrides, actor PBR, window fading on actors, wetness, new effects and runtime shader compilation are deferred.
- The bundled Midori School scenario contains no actor placements. Add a compatible definition to the project and exercise actor behaviour in a dedicated test scene without changing the authored school layout.
- No legacy manifest reader is required. Update maintained examples and fixtures to use the new authoring model.
