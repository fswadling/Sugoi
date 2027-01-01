# Feature Specification: Simplify shader programs

**Feature Branch**: `main` (feature directory `132-simplify-shader-programs`)

**Created**: 2027-01-01

**Status**: Draft

**Input**: Replace composable shader combinations with explicit programs. Keep named definitions and allow painted variables to read multiple named RGBA maps on one target. Remove independent lighting and outline choices, including cel grass. New rendering styles should be introduced as dedicated programs.

## Clarifications

### Session 2027-01-01

- Q: How should actor and static shaders be separated? → A: Use one shared library with distinct strongly typed actor and static programs, references and assignments.
- Q: Should face lighting remain configurable on AnimeActor? → A: Specialised face lighting and outlines are always enabled.
- Q: Which program changes are allowed on an existing shared definition? → A: Only Standard ↔ Grass, preserving ground settings and paint.
- Q: How should texture layers and painted variables share RGBA channels? → A: On the primary map each channel has one definition, either unused, Blend with an optional texture, or Independent. Variables can use either active role.
- Q: Which combinations of painted coverage should the grass shading-order validation check? → A: Every combination the maps can jointly reach — primary Blend channels share the 100% budget, while independent channels and separate maps vary independently.
- Q: What should happen when a map is damaged but the resolved program does not read it? → A: Render normally; only damaged maps the resolved program consumes show the diagnostic, and dormant damaged maps stay recoverable.
- Q: Which bindings does "Reset contrast to defaults" restore? → A: The four contrast bindings, the backlight tint colour and the ten shading bindings; the seven appearance bindings and all paint stay unchanged.
- Q: Is there a limit on how many additional maps one definition may declare? → A: No cap; only the maps a binding consumes enter a draw's GPU working set, at most 24 array layers.
- Q: Does the painted-lighting grass fixture have its own frame-time gate? → A: No; its frame times and layer count are recorded alongside the SC-006 baseline, and SC-006 remains the only performance gate.

### Scope update — multiple maps

Standard and Grass share one primary map for texture blending and variables, plus optional named maps for independent controls. Every map has exactly four channels. Texture blending across maps is deferred.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Choose a program that fits the object (Priority: P1)

As a scene author, I want to choose a named shader and edit only the settings that make sense for its program. I should never need to discover by trial and error which combinations work.

**Why this priority** — This is the main simplification. The same four choices must make sense in the editor and the saved project.

**Independent Test** — Create one definition of each program. Inspect the choices on an environment part, a prop, a material slot and an actor. Save, reopen and check each assignment.

**Acceptance Scenarios**

1. **Given** a new definition, **when** I choose Standard, Window, Grass or AnimeActor, **then** the editor presents that program's controls without a lighting selector, modifier stack, face-lighting toggle or outline switch.
2. **Given** definitions of all four kinds, **when** I assign a shader to static geometry, **then** the picker excludes actor definitions. Actor assignments and the project actor default offer only AnimeActor definitions.
3. **Given** a shared Window definition on a mesh with glass and opaque frames, **when** I approach from the configured side, **then** the glass retains its existing proximity fade and the frames retain their ordinary appearance. Reversing one assignment's inside direction leaves other uses unchanged.
4. **Given** an actor using AnimeActor, **when** I animate it and rotate the light, **then** its body, face and silhouette retain the existing default character appearance in the editor and playback.

### User Story 2 - Keep painting the ground and grass together (Priority: P1)

As a level artist, I want to paint paths, material properties and grass on the same surface without losing any of my work when I add or remove grass.

**Why this priority** — The existing four-channel paint map and variable mappings are the parts of the system authors rely on.

**Independent Test** — Start with two placements sharing a Standard definition over imported ground. Use Blue for a blended path texture, Red and Green for independent grass controls and Alpha for painted roughness. Convert to Grass, paint only the first placement, then disable, enable, remove and undo removal of grass. Repeat with a project texture as the base. Then test two additional maps with matching channel colours as described in SC-008, and painted grass lighting as described in SC-009.

**Acceptance Scenarios**

1. **Given** a Standard surface without paint, **when** I add grass, **then** the ground and assignments stay intact. Constant grass settings work immediately without creating a texture or painting a map.
2. **Given** the four-channel setup, **when** I paint density and height independently, **then** the path and roughness remain intact. Grass in surface colour mode follows the blended ground at each root. The other placement keeps its own paint.
3. **Given** an existing Grass definition, **when** I disable and re-enable it, **then** all grass settings return unchanged. Removing grass returns the definition to Standard, retains the ground and paint, and undo restores the exact previous definition.
4. **Given** a shared definition used in multiple zones, **when** I change a painted variable's endpoints, **then** visible uses update immediately from their own maps. Undo, redo, save and reload preserve the expected values and samples.
5. **Given** a Blue Blend channel with a path texture and a grass density mapping from 250 to 0 blades per square metre, **when** I paint the path, **then** the same stroke increases path coverage and reduces grass density. Undo restores both effects together.
6. **Given** a primary Ground map with four texture layers, **when** I add Vegetation and Detail, **then** I can paint height on Vegetation.Red and roughness on Detail.Red without altering Ground.Red, the path or the other placement.
7. **Given** height and width both read Vegetation.Red, **when** I rename or reorder maps, **then** both still read the same paint. Removing a referenced map is blocked until I rebind its consumers. Undoing removal of an unreferenced map restores its samples.
8. **Given** a Grass definition shared by two lawns, **when** I paint transmission and brightness on one lawn, **then** only its painted area changes. The blades retain the painted response as they sway and both lawns still respond to the moving sun.
9. **Given** a path channel that already reduces grass density, **when** I also bind tip lightening to it, **then** one stroke drives both effects and the texture. Undo restores all three together.

### User Story 3 - Open and maintain the existing project (Priority: P2)

As a project author, I want the bundled school scene to survive the simplification and the saved project to say directly which program each definition uses.

**Why this priority** — The school scene exercises all four programs, including shared windows and a painted lawn. It provides a concrete comparison for the refactor.

**Independent Test** — Compare the school scene before and after conversion at fixed viewpoints, light, wind time and grass quality. Inspect the saved definitions and reopen the project. Try invalid edits and malformed reloads on a separate copy.

**Acceptance Scenarios**

1. **Given** the converted school project, **when** I open it, **then** Standard uses Standard, SchoolGlass uses Window, Grass uses Grass and ActorStandard uses AnimeActor. The actor default, assignments and paint still resolve by their existing names.
2. **Given** an in-use definition, **when** I rename it, **then** live and registered references follow the rename. Duplication creates an independently editable definition. In-use deletion protection and usage listings still work.
3. **Given** a working project, **when** I reload a file with an unsupported program, an incompatible assignment or a setting belonging to another program, **then** Sugoi identifies the offending definition or assignment and preserves the last accepted scene and history.

### Edge Cases

- A mesh with mixed material slots may use distinct compatible definitions. All painted slots on a target share the target’s maps by stable identity. Conflicting roles for the same map and channel must be diagnosed before accepting a change.
- Missing paint means zero coverage. A damaged map shows the diagnostic only when the resolved program consumes it; a damaged map nothing consumes renders normally and stays untouched and recoverable through the paint panel. Neither condition silently discards authored settings.
- An inherited Window assignment can override the inside direction. A nearer explicit program selection starts a new scope and does not inherit an unrelated window override.
- If converting a shared definition would invalidate any existing use, including one in an unloaded registered scenario, the edit fails atomically and identifies that use.
- An explicitly disabled Grass definition keeps its settings. A removed or unused paint consumer leaves dormant samples available under the existing paint rules.
- An old project format or unknown program must never be silently reinterpreted as Standard.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001** Each named library definition MUST select exactly one of Standard, Window, Grass or AnimeActor and carry only that program's valid settings. The authored model MUST make nested programs, independent lighting selection, static cel variants, optional outline modifiers and settings from unrelated programs impossible to construct.
- **FR-002** The Shaders panel and symbolic project manifest MUST expose the same program choices and settings. Authors MUST be able to create, inspect, duplicate, rename, assign and locate uses of shared definitions. Program-specific controls MUST appear only where applicable.
- **FR-003** One shared library MUST contain distinct actor and static program types. References and assignments MUST also have distinct types so neither family can be used in place of the other. Validate external names against the required family when loading. Static assignments MUST resolve only to Standard, Window or Grass. Actor assignments and the project actor default MUST resolve only to AnimeActor. Preserve existing layer, part, prop and material-slot inheritance, nearest explicit selection, per-assignment window overrides, and missing-reference diagnostics.
- **FR-004** Standard MUST support ordinary imported materials without painting, a tiled project texture as an alternative base, blended texture layers and optional constant or painted roughness and metallic values. Preserve existing mesh transparency eligibility and ordinary imported rendering.
- **FR-005** Window MUST own the existing fading glass behaviour and inside direction. Only eligible transparent glass fades. Other submeshes retain ordinary imported rendering. Inside direction overrides MUST apply only to a resolved Window definition.
- **FR-006** Grass MUST own a Standard-equivalent ground material and the current procedural grass appearance. Preserve density, height, width, curvature, variation, wind response, slope limits, colour sources and applicable brightness, contrast, backlighting and lighting-shaping controls. Preserve the current smooth grass lighting, wind motion, distance behaviour and quality settings. Remove the cel grass variant and its band controls.
- **FR-007** AnimeActor MUST always use the established skinned cel body shading, specialised lighting on face regions and outline pass. Neither the editor nor the manifest may expose a switch for face lighting or outlines. Preserve animation, face selection, actor assignment, new-actor default selection and diagnostic behaviour. Authors MUST NOT need to configure rendering passes.
- **FR-008** Authors MUST choose a program at creation. Only Standard and Grass may convert into each other in place. All other program changes require a separate definition and reassignment. Standard and Grass MUST share the same ground and painting capabilities. Adding or removing grass MUST be an explicit undoable conversion preserving definition identity, compatible assignments, ground material, channel definitions, mappings and paint. Removing grass discards only grass-specific settings. Disabling it retains them.
- **FR-009** Every Standard or Grass definition MUST have one primary map and allow additional named maps. Each part or prop owns separate paint for these maps, shared across applicable slots. All maps on a target MUST use the same footprint, projection and resolution. On the primary map define each RGBA channel once as unused, named Blend with an optional texture, or named Independent. The texture belongs to the Blend definition. An unused or Independent channel cannot carry a texture. An unused channel declares no paint role and does not change a paint map's retained role, so a channel painted under another slot keeps its dormant role. Blend channels share the existing coverage budget. Independent channels can each reach full coverage. When converting the bundled project, represent each formerly implicit texture channel as a named Blend channel with its existing texture, tiling and effective name. Preserve dormant paint.
- **FR-010** Preserve Constant and Painted variable mappings, allowed ranges, increasing and decreasing endpoints, sharing a channel between consumers and the original-material endpoint where supported. Every painted ground or grass variable MUST identify a map and an active Blend or Independent channel on that map. Multiple variables may use the same channel, including one that also blends a texture. A painted value MUST interpolate from its zero endpoint to its full endpoint using the selected channel's coverage. Grass values MUST remain paintable without a dedicated grass texture.
- **FR-011** Preserve brush size, strength, painting, erasing, target boundaries, channel and consumer labels, per-placement duplication, undo, redo, reset, recovery, streaming and registration. No conversion or shared definition edit may rewrite a target's paint samples.
- **FR-012** Valid shared edits MUST retain live preview and update visible uses by the next displayed frame, subject to the existing progressive grass generation budget. A completed edit or conversion MUST produce one undo step. Cancellation, rejection and unchanged edits MUST leave accepted data and history unchanged.
- **FR-013** Keep validation for numeric ranges, resource names and references, mesh eligibility, channel conflicts, missing definitions and invalid external input. Reject malformed program settings with an actionable diagnostic. Preserve the existing protection of the last accepted project during failed reloads.
- **FR-014** Save definitions directly as named program choices with their settings in the project manifest. Preserve references in registered scenarios and assignments. Convert the bundled project and maintained examples together, retaining all relevant authored values, texture references and paint assets.
- **FR-015** New rendering styles MUST be introduced as explicit programs with their own supported settings and rendering behaviour. A program may use multiple internal rendering passes. Remove obsolete composition and unused variant selection paths. No author action may require a shader generation or compilation step.
- **FR-016** Each additional map MUST define Red, Green, Blue and Alpha once each as unused or named Independent. All four can reach full strength simultaneously. Only the primary map supports Blend and textures. Painting any map MUST leave every other map untouched.
- **FR-017** Authors MUST be able to add, name, reorder and remove additional maps, rename the primary map, select a map before painting and see map and channel names in binding and consumer lists. Map names MUST be unique within a definition. Map identity MUST survive rename, reorder, duplication and conversion. Block removal of the primary map or a map still referenced by a binding. Preserve dormant paint on removal and restore it on undo. A newly created map with a reused name starts empty. There is no cap on the number of additional maps; only the maps a binding consumes enter a draw's GPU working set (the primary map plus at most 23 consumed sources).
- **FR-018** Untouched maps MUST read as zero without creating paint assets. Strokes, erase, reset, recovery and undo MUST affect only the selected map on the selected target. Preserve every map through duplication, streaming, registration, save and reload. Damaged-map recovery MUST remain available for every map entry, including dormant ones. Reject ambiguous or missing binding sources and incompatible map layouts without changing accepted state or history.
- **FR-019** Grass MUST offer Constant or Painted for all 21 scalar controls. These cover density, height, width, curvature, variation, wind response and maximum slope, plus clump brightness, clump contrast, colour grouping, colour patch scale, sparse and dense root shade, tip lightening, transmission, leaf gain, per-blade lean, curvature lean, clump lean, diffuse floor and slope bias. Use the same map, channel, zero and full controls as other painted variables. Preserve existing defaults and previously fixed values as constants. Keep colour pickers, colour mode, enablement, scene lighting and zone wind independent of these bindings.
- **FR-020** Each blade MUST use its root coverage for every painted parameter throughout wind motion. Painting lighting response alone MUST preserve blade placement, shape, ground colour and the scene light. Preserve the existing directional light response, shading equations and density-dependent root shading. Painting maximum slope changes eligibility at the root.
- **FR-021** Validate ranges, active sources and ordering for every coverage combination the maps can jointly reach before accepting edits or loads, including disabled grass: primary Blend channels share the 100% budget, while independent channels and separate maps vary independently. Tip lightening MUST exceed sparse root shade, which MUST exceed dense root shade. Reject invalid combinations — including a binding mode change that would leave an invalid constant or endpoint — with the affected names and preserve accepted state and history. Resetting contrast MUST restore the four contrast bindings, the backlight tint colour and the ten shading bindings to their defaults in one undoable edit, leaving the seven appearance bindings (density, height, width, curvature, variation, wind response and maximum slope) and all paint unchanged.

### Key Entities

- **Program** — An engine-provided rendering behaviour with a fixed set of supported settings and eligible targets.
- **Shader definition** — A named, reusable choice of program and its authored values in the project library.
- **Assignment** — An actor assignment references an actor definition. A static assignment references a static definition or inherits one at an eligible scope. Only static assignments can carry a window direction override.
- **Ground material** — The base, texture contributions, channel definitions and material property mappings shared by Standard and Grass.
- **Paint target and binding** — A part or prop owns its set of maps (the model and manifest call the additional maps *extra maps*). The shared definition owns their layouts. A binding on the shared definition reads a constant or derives a value from a channel on that target.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001** Create, save and reopen one definition of each of the four programs. All four share one library and retain exactly their supported settings. Verify that substituting an actor reference for a static reference or vice versa is rejected by the type system. Across the static, actor and actor-default pickers there are zero incompatible program choices and zero independent lighting-model, face-lighting or outline selectors. Verify that saved AnimeActor definitions contain neither toggle.
- **SC-002** On both imported and project-textured bases, check all four channels at 0%, 50% and 100% coverage. Every mapped value agrees with its endpoints and interpolation within one paint step. For Story 2’s shared Blue channel, verify that 0%, 50% and 100% path coverage yield nominal densities of 250, 125 and 0 blades per square metre within one paint step. Painting one placement changes zero samples on the second placement.
- **SC-003** Across Standard → Grass → Standard, undo, redo, save and reload, all original ground values, paint samples and assignment references match. Disabling and re-enabling grass restores every grass value. Each completed conversion adds exactly one history entry for all uses of that definition. Verify that Window and AnimeActor offer no in-place conversions and that Standard and Grass offer only each other.
- **SC-004** At matched viewpoints in editor and playback, compare the four school definitions against the pre-change scene. Verify unchanged ground and path appearance, lawn coverage and wind, window fading from both sides, opaque frames, face lighting and silhouettes. No manual reassignment, repaint or material retuning is required.
- **SC-005** Test invalid program fields, wrong-target assignments, missing textures, conflicting channel roles and unsupported formats. Every case reports its cause with zero changes to accepted project data or history. Valid edits remain undoable afterwards.
- **SC-006** Repeat the existing High grass benchmark at 1920 × 1080 on the reference machine. At least 95% of frames complete within 1/60 second on the established 60-second route through the 100 × 100 m meadow at 400 nominal blades/m².
- **SC-007** Review the supported program definitions and their editor and manifest choices. Each has a single set of permitted settings. No definition can contain another program or select an unsupported lighting or outline combination. Creating each program and editing Standard, Window and Grass in a running project requires zero manual build or restart steps; AnimeActor has no settings to edit and is verified for creation, assignment and read-only presentation.
- **SC-008** On imported and project-textured bases, exercise a four-texture primary map and two additional maps on two placements. Verify same-colour sources on different maps at 0%, 50% and 100% within one paint step. Check all four independent channels at full strength together. Require zero sample changes on other maps or placements after a stroke, erase, reset or recovery. Verify one undo step per stroke, correct preview and playback, and identical source identities and samples after rename, reorder, conversion, undo/redo, streaming and save/reload. Record baseline and multi-map frame times and resident paint layers on the SC-006 route; the SC-006 gate is unchanged.
- **SC-009** Verify all 21 controls as constants and at 0%, 50% and 100% paint within one paint step, including decreasing values and shared sources. Confirm transmission, brightness and root shading vary between painted regions in editor and playback while the same roots retain their settings under wind and respond to rotating light. Check maximum slope on either side of the threshold. Require identical bindings and samples after save/reload and undo/redo, zero changes to unrelated placements and zero accepted invalid ranges or orderings. Record the painted fixture's frame times, layer count and resident paint texture memory alongside the SC-006 baseline; SC-006 remains the only performance gate. Confirm unused declarations and definition duplication allocate no resident layers; after a preview is cancelled and its replaced resources retire, residency returns to its pre-preview level with no growth across repeated previews. The constant school scene and performance checks in SC-004 and SC-006 still apply.

## Assumptions

- The four programs replace the previous authoring choices. Static cel rendering and independently selectable actor effects are retired.
- The bundled project is converted directly. Maintaining a general loader or migration tool for historical composition formats is outside scope. Unsupported formats receive a clear error.
- Existing behaviour from features 124–131 remains in force for retained capabilities. This feature supersedes their requirements for arbitrary combinations, lighting variants, actor toggles and obsolete format support.
- Water, new visual effects, new paint tools, user-authored shader code and runtime shader compilation are out of scope. The existing build process for engine-supplied shaders remains available.
