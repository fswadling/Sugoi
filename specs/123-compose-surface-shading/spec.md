# Feature Specification: Composable Surfaces and Lighting

**Feature Branch**: `main` (feature directory `123-compose-surface-shading`)

**Created**: 2026-12-30

**Status**: Draft

**Input**: Refactor existing window glass, actor cel shading and physically based rendering (PBR) into a composable system. Expose supported compositions through project manifest S-syntax. Defer painted layers and splat maps.

## Clarifications

### Session 2026-12-30

- Q: Must earlier Sugoi project files remain compatible? → A: No. There are no released projects to support. The bundled example can be updated directly.
- Q: Should general surface assignments replace pane selection? → A: Yes. The window modifier owns window settings, with no separate pane selection.
- Q: At what level can authors assign surfaces? → A: Whole objects or environment parts with optional per-material-slot overrides.
- Q: Do we need named, reusable surface definitions now? → A: Defer them. Store each composition inline on its assignment.
- Q: How should authors edit inline compositions? → A: Use a generic recursive surface expression editor in the existing Inspector.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Preserve the existing scene (Priority: P1)

As a scene author, I can open Midori School and keep the appearance of my buildings, fading windows and animated characters using the bundled example in the current format.

**Why this priority**: The Midori School example is the reference for the three behaviours being extracted.

**Independent Test**: Compare equivalent Midori School scenes before and after the change at fixed camera positions, actor poses and light directions. Include one pane with a finish and one without.

**Acceptance Scenarios**:

1. **Given** ordinary scenery, **when** the sun or camera moves, **then** colour, surface detail, reflections, emission, cutouts and transparency follow the existing PBR appearance.
2. **Given** a pane assigned window fade, **when** viewed from outside at distances of 6, 6.5 and 7 metres from its nearest point, **then** its fade is respectively zero, half and full. From the inside or on the dividing plane it stays at its authored appearance.
3. **Given** an actor turning through sunlight while moving and changing expression, **when** viewed from front and back, **then** the body keeps its two light bands, the face keeps its characteristic front lighting and sun response, and the outline and cutouts follow the animated silhouette.

---

### User Story 2 - Reuse lighting across different objects (Priority: P1)

As an artist, I can give one copy of a school desk the same cel lighting as a character and leave another copy physically shaded. I can independently choose how a fading window is lit.

**Why this priority**: Reusing the same lighting on different geometry and the same modifier under different lighting demonstrates that the separation works.

**Independent Test**: Place two copies of one prop and two copies of one fading pane. Choose PBR for one of each and cel for the others. Change sunlight, approach the panes, then remove the overrides.

**Acceptance Scenarios**:

1. **Given** two copies of a prop, **when** one uses cel lighting, **then** it follows the actor body’s light bands without face treatment or outlines. Its sibling and the source asset remain unchanged.
2. **Given** two fading panes under different lighting, **when** the camera crosses the fade interval, **then** opacity and finish inputs change identically before each lighting model evaluates the surface. A cel surface may ignore roughness.
3. **Given** overlapping fading and ordinary glass separated by an actor, **when** camera movement reverses their order, **then** all panes retain their own settings and the actor occludes the correct surfaces.
4. **Given** a mixed glass-and-frame part, **when** the fade modifier is removed or restored, **then** only eligible glass loses or regains the modifier. The lighting choice survives both edits.
5. **Given** two copies of a door with cel lighting, **when** one glass material slot receives a PBR window override, **then** every submesh using that slot on that copy uses the override. Its frame and the other copy stay cel shaded. Clearing the override restores cel lighting on the glass.

---

### User Story 3 - Edit the same expression in the Inspector and manifest (Priority: P2)

As a project author, I can expand and edit the nested parts of a surface in the Inspector and read the same composition in manifest S-syntax.

**Why this priority**: Authors can try supported compositions in the scene and review the saved choices as text.

**Independent Test**: In the Inspector, set cel lighting on a door and override its glass slot. Wrap the imported material in window fade, change its inside direction, undo and redo. Save, edit the lighting in the manifest and reopen the project.

**Acceptance Scenarios**:

1. **Given** two placements with different inline assignments, **when** the project is saved and reopened, **then** both retain their lighting and each keeps its own material and placement data.
2. **Given** two panes using window fade with opposite local inside directions, **when** reloaded, **then** each retains its direction. Editing one assignment leaves the other unchanged.
3. **Given** an unknown modifier or unsupported combination, **when** the project is validated, **then** the author sees the offending assignment and the reason. No unrelated appearance is silently substituted.
4. **Given** an inherited slot, **when** I create an override, add a modifier and expand it, **then** I can inspect its input and edit its settings in place. Removing the modifier preserves the input and lighting. Clearing the override restores inheritance.
5. **Given** a saved composition, **when** I change only its lighting in the manifest and reopen it, **then** the Inspector shows the new lighting and the same nested expression. A duplicate fade attempt leaves the last valid expression intact and explains the restriction.

### Edge Cases

- A mirrored or rotated placement keeps its intended visible sides and pane interior. A large pane uses the closest point even when its centre is distant.
- A missing finish leaves colour and roughness unchanged. A finish alone never enables fading. Invalid bounds disable fading.
- An actor facing a vertical sun retains the established face-light fallback. Transparent hair and eye cutouts remain clear through the outline.
- Hiding, unloading and restoring a layer or replacing a scene must never transfer an old assignment to another prop or part.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Existing actors, ordinary scenery and fading windows MUST use one composition model. Authored values choose the base material, optional surface modification and lighting; the resolved binding distinguishes geometry, sampled material, surface modification, lighting and optional outline. Geometry and outline are technique-level selections, not authored composition fields. The project format may change freely. Loading or migrating older manifests is outside scope.
- **FR-002**: The model MUST support an imported material as a leaf and a modifier taking another surface as input. The first supported modifier is window fade. Lighting MUST evaluate the resulting surface once. Unsupported nesting, including duplicate explicit fades, MUST be diagnosed.
- **FR-003**: Authors MUST be able to author each composition inline in project manifest S-syntax on a standalone prop, an environment part or a material slot. Each composition specifies the imported base, optional window fade and PBR or cel lighting. Saving and loading MUST preserve these choices. A prop or part may also override individual material slots. The effective assignment MUST be the slot override, otherwise the whole-object assignment, otherwise the imported default. Clearing either level MUST reveal the next applicable choice. Overrides MUST survive saving and reopening and remain local to that prop or part.
- **FR-004**: Only a surface assignment containing the window fade modifier MUST enable fading. The modifier owns window settings, including the local inside direction supplied per assignment. It applies only to submeshes whose material uses the Blend alpha mode. Opaque frames, masked surfaces and glass without the modifier MUST remain unaffected. A mixed target is legal when at least one matching submesh is blended: the fade applies to those submeshes and is omitted on the others without error. A target with no eligible blended submesh MUST reject the fade and report why. Authors MUST be able to change lighting and fade independently.
- **FR-005**: Window fade MUST preserve the direction, closest-point distance, smooth 6–7 metre transition and optional finish of spec 120. It MUST mix authored opacity toward one and keep the original transparent ordering rules even at full fade.
- **FR-006**: PBR MUST retain current material factors, normal detail, metallic and roughness response, emission and lighting. Static cel MUST share the actor body’s band response while preserving the static material’s opacity, cutout and sidedness rules.
- **FR-007**: Actors MUST retain animation, facial expressions, body shading, face-specific lighting, cutouts and existing outline behaviour. Face treatment and outlines MUST remain independent of ordinary cel lighting.
- **FR-008**: Each standalone prop and environment part MUST retain its own effective appearance across edits, camera movement, mirrored transforms, scene replacement and layer streaming. Transparent surfaces MUST remain globally ordered behind or in front of each other as appropriate, respecting opaque scenery and actors.
- **FR-009**: The same lighting and modifier behaviours MUST be reusable across the supported combinations without duplicating effect rules in visibility, grouping, ordering or geometry submission. Objects differing only in pane bounds or direction MUST remain eligible to draw together when ordering permits.
- **FR-010**: Moving the camera alone MUST NOT cause repeated authoring resolution or fade-driven instance updates. Existing visibility and transparency reordering work remains permitted. An unchanged view MUST perform no redundant instance rebuilds or uploads and no authoring work.
- **FR-011**: Invalid references, unsupported lighting or modifier choices and incompatible targets MUST produce diagnostics that identify the scenario, zone, owner, slot or Whole, expression path and reason. Assignments with missing targets MUST survive saving, report the unresolved target and resume when it returns.
- **FR-012**: The existing Inspector MUST provide one recursive expression editor for prop, part and material-slot assignments. Authors MUST be able to distinguish inherited and explicit choices, create and clear overrides, choose lighting, expand modifier inputs, wrap an expression, edit parameters and remove a wrapper while retaining its input. Each committed edit MUST support undo and redo and update the scene. Invalid edits MUST leave the prior valid assignment intact.

### Key Entities

- **Surface composition** — An inline description of the base, optional modifier and lighting choice. Authored compositions carry no geometry or outline; those are technique-level selections.
- **Placement** — One standalone prop or one environment part as placed in a zone. Each placement owns its assignments.
- **Surface assignment** — A composition attached to a placement, optionally restricted to one of its material slots.
- **Resolved surface binding** — The effective appearance and resources shared by compatible draws. Per-placement values such as pane bounds remain independent.
- **Lighting model** — The response of an evaluated surface to scene light. The actor face has additional directional behaviour.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: The bundled Midori School example opens in the new format. Matched before-and-after views pass every appearance check in Story 1, including the three exterior distances and the interior view.
- **SC-002**: All four combinations of ordinary or fading surfaces with PBR or cel lighting work in one scene. A slot override affects only its targeted slot on one placement. Changing one assignment affects zero sibling placements. Clearing all overrides restores the original appearance.
- **SC-003**: A project containing inline object and slot assignments survives two save and reopen cycles with identical effective choices. Each invalid example in Story 3 identifies its cause and location.
- **SC-004**: The existing 600-frame warmed camera-motion check retains zero per-frame allocations attributable to surface selection or fade. A fixed view produces zero redundant instance rebuilds or uploads. Camera reversal passes Story 2’s ordering check.
- **SC-005**: A maintainer can trace both forms of cel body lighting to one rule and both glass combinations to one fade rule. No effect-specific decision is needed in scene visibility, draw grouping or transparent ordering.
- **SC-006**: Complete Story 3 on both a whole part and a material slot. Undo and redo each edit with exact restoration of the expression and appearance. After reopening, all supported values and nesting agree between Inspector and manifest.

## Assumptions

- Existing material, pane, actor and scene behaviour follows specs 040, 041, 085, 116, 119 and 120 and the current Midori School project. Reference comparisons use identical assets, lighting, poses, camera and display settings.
- Window controls edit general surface assignments. The bundled example uses these assignments for all fading panes. A target with no submesh in the Blend alpha mode cannot accept window fade.
- Actor defaults participate in the composition model. New actor overrides, actor PBR, static outlines and a separate node graph are outside this increment.
- The first release supports only the combinations above. Named surface libraries, painted layers, splat maps, multi-material blending, grass, water, wetness, arbitrary shader authoring and a general material compiler are deferred. Planning may choose how supported compositions are realised.
