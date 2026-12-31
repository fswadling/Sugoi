# Feature Specification: Reusable texture library and texture surfaces

**Feature Branch**: `126-texture-library-surfaces`

**Created**: 2026-12-31

**Status**: Draft

**Input**: Let authors define named textures independently of imported models and use them as surfaces in the project shader library. Establish a project texture library that future painted layers can reuse. Project texture images live in a dedicated directory under the project assets root, distinct from images belonging to actors, environments, props or skies. Load project textures at project startup; do not watch or live-reload image files while the project is open. Leave blending, painting and grass generation for later features. Do not introduce an intermediate coverage mask.

## Clarifications

### Session 2026-12-31

- Q: When a surface is scaled, should the texture stretch with it or maintain a consistent physical size? → A: Maintain tile size in metres. Moving and rotating the surface carries the pattern with it.
- Q: What should a reusable texture resource contain? → A: A required base colour image and optional normal, roughness, metallic and emissive maps, with sensible defaults for omitted maps. Roughness and metallic are standalone linear scalar images sampled from the red channel, not packed channels.
- Q: How should cel shading respond to these additional material maps? → A: Use base colour, normal and emissive maps. Ignore roughness and metallic while retaining both for PBR.
- Q: How should Sugoi respond when an artist edits a texture image externally while the project is open? → A: Project texture images are loaded once when the project opens. Changes to image files on disk are not reloaded while the project is open; they take effect after reopening the project.
- Q: Where should project texture images live? → A: In a dedicated project texture directory under the project assets root (`assets/textures/`), separate from actor, environment, prop and sky image directories.
- Q: Where should authors manage reusable texture resources in the editor? → A: In a dedicated Textures panel with material map controls and shader usage listings, accessible directly from the Shaders panel.
- Q: When the project opens, should every image under the dedicated project texture directory be loaded, or only images currently referenced by a texture resource? → A: Every image in the dedicated project texture directory is validated and its immutable source image data retained at startup; all readable ones are immediately available to the chooser and every texture resource. Role-specific preparation derives from that retained data without further filesystem access.
- Q: Should project texture graphics memory be uploaded on demand under an LRU budget shared with environment assets, or uploaded eagerly at startup? → A: Prepare immutable source image data for every readable image at open, upload the role-specific graphics-memory representations required by the current resources at open, derive and upload newly selected role representations from the retained data without filesystem access, and keep those representations resident for the session. Project textures follow the eagerly loaded actor/prop pattern for now; demand-based residency and a shared environment/project GPU budget are deferred to a later feature.
- Q: Should the existing external project-manifest reload still work for texture resources, validating against images loaded at startup? → A: Keep existing external project-manifest reload; accept candidates whose texture references resolve to startup-loaded images and reject unavailable or out-of-directory references. Image files themselves are not watched or reloaded.
- Q: Should project texture images in subdirectories beneath `assets/textures/` be discovered and selectable recursively? → A: Scan recursively and allow images in any subdirectory under `assets/textures/`, storing assets-root-relative paths such as `textures/ground/grass.png`.

## User Scenarios & Testing

### User Story 1 - Texture the school lawn without editing the model (Priority: P1)

An environment artist wants a repeating ground texture on Midori School's Lawn. The model has a flat colour and no texture coordinates on that part. The artist names an image from the dedicated project texture directory in the project, chooses it in a shader definition and assigns the definition to Lawn. The scene shows the result while the artist works. The artist can return to the original imported appearance at any time.

**Why this priority** The lawn is a real project surface that currently requires source asset changes to show a new image. This is useful on its own and establishes a reusable texture source for later painting.

**Independent Test** In a disposable copy of Midori School, create a named checker texture from an image in the dedicated project texture directory, apply it only to Lawn, adjust repeat size, register the scenario and reopen it.

**Acceptance Scenarios**

1. **Given** an opaque lawn without texture coordinates, **when** the author picks an image from the project texture directory, names it and assigns a texture surface to Lawn, **then** a repeating pattern appears on Lawn, surrounding parts keep their appearance and the source model remains unchanged.
2. **Given** a patterned lawn, **when** the author doubles the repeat size, **then** the number of repeats along a fixed distance in metres halves. Undo restores the prior pattern and redo restores the larger pattern.
3. **Given** the lawn has a local assignment, **when** the author saves a shared resource edit before registering the scenario, **then** reopening the saved scenario still shows its previous assignment. After registration the new assignment survives reopening and switching zones.
4. **Given** a textured part, **when** the author removes its local selection, **then** the inherited surface returns. Selecting an imported surface explicitly restores the model's own material under the selected lighting.
5. **Given** the project contains images in both the dedicated project texture directory and actor or environment asset directories, **when** the author opens the project texture image chooser, **then** only images from the dedicated project texture directory are offered, and no actor or environment image is treated as a project texture.

---

### User Story 2 - Reuse one image with different looks (Priority: P1)

An artist uses the same image on a path and a courtyard. The path uses cel lighting and a small repeat size. The courtyard uses physically based lighting and a larger repeat size. Replacing the resource's image with another loaded project texture should update both. Changing one definition's repeat size should affect only that definition's users.

**Why this priority** Shared images are useful only if the artist can predict the scope of each change and reuse a model in different ways.

**Independent Test** Start with a project containing two instances of one opaque model, two definitions referring to one texture and an unrelated third placement. Exercise both shared-resource and definition edits.

**Acceptance Scenarios**

1. **Given** two definitions using one texture, **when** the author selects a different valid image from the project texture directory for the resource, **then** both placements show that image and retain their own lighting and repeat sizes. The unrelated placement is unchanged.
2. **Given** two copies of the same mesh, **when** the author assigns different textures to the same material slot on each, **then** both display correctly together. Slots inheriting the parent definition retain that appearance.
3. **Given** an assigned texture definition, **when** the author duplicates it and changes the copy's image selection, **then** the original definition, shared resource and existing assignments stay unchanged.
4. **Given** a placement with a visible pattern, **when** it moves or rotates, **then** the pattern follows it. Hiding, unloading and returning to the placement restores the same mapping and current shared image.
5. **Given** a PBR surface using only base colour, **when** the author adds each optional map and then clears it, **then** the corresponding property changes and returns to its default. The other maps retain their alignment and selections through undo, redo and reopening.
6. **Given** a texture resource with all five maps, **when** the author switches a definition from PBR to cel, **then** normal detail affects the cel lighting bands and emissive areas remain visible in shadow. Changing only roughness or metallic has no visible effect under cel lighting. Switching back to PBR uses the current selections for all five maps.

---

### User Story 3 - Manage shared textures safely (Priority: P2)

An author wants to find every definition using a texture, rename it and remove obsolete entries without breaking a saved scene. A missing image should be easy to locate and repair after the project opens.

**Why this priority** A single reference can affect several scenarios, including ones the author cannot currently see.

**Independent Test** Open a project with a texture referenced by one assigned and one unused definition. Rename the resource, attempt deletion, replace its image with an invalid path and repair a missing image after reopening.

**Acceptance Scenarios**

1. **Given** a texture referenced by two definitions, **when** the author inspects its uses and renames it, **then** both definitions are listed and both references follow the rename in one undoable change, including the unused definition.
2. **Given** a referenced texture, **when** deletion is attempted, **then** the editor identifies the blocking definitions and leaves the project unchanged. Once the last reference is removed the entry can be deleted without removing the image file.
3. **Given** a working texture, **when** an invalid replacement or an invalid external project edit is proposed, **then** the last accepted project and appearance survive, with a diagnostic identifying the problem. A later valid change succeeds.
4. **Given** an image disappeared while the project was closed, **when** the project opens, **then** the resource and its references remain available for repair, affected surfaces show the diagnostic appearance and unrelated content remains usable. Choosing another readable project image or repairing the file and reopening repairs all affected uses.
5. **Given** a saved resource has two missing optional maps, **when** the author replaces one with a readable project image, **then** that replacement is accepted and usable while the other unchanged map remains reported missing until it is repaired separately.
6. **Given** the project is open with project textures loaded at startup, **when** an image file in the project texture directory is modified, added or removed on disk, **then** the running project's textures and appearances remain those loaded at startup until the project is reopened.
7. **Given** a shader definition referring to a shared texture, **when** the author chooses Open in Textures, **then** the dedicated Textures panel gains focus with that resource selected. The author can inspect each assigned image path, identify empty or unreadable maps and see all referencing definitions without changing the scene selection.

### Edge Cases

- An image with transparent pixels is used for colour on opaque geometry. Its transparency must not create holes or change drawing order.
- A mesh has missing or overlapping texture coordinates. The planar pattern must still repeat. Vertical faces may stretch under horizontal projection.
- A material slot is shared by several submeshes. All targeted submeshes use the same local mapping origin without restarting the pattern at individual bounds.
- A broad assignment covers both opaque and transparent materials. An explicit child selection may exclude transparent material from the textured scope.
- A resource is renamed while its only assigned scene is unloaded. References must remain valid without opening the scene.
- An actor, environment, prop or sky image is referenced as a project texture path. The reference must be rejected because it lies outside the dedicated project texture directory.
- A project texture image is added, removed or edited while the project is open. The running session must continue using the startup-loaded images until reopened.
- A resource has several missing maps and the author repairs them one at a time. Each repair must be accepted independently while the remaining missing maps stay reported.
- A readable image fails graphics-memory upload during project opening or an editor change. Startup failures show the diagnostic appearance for the affected resource without affecting unrelated resources; edit failures preserve the previous resource and history.
- A negative, zero or non-finite repeat size, blank name, duplicate name, missing reference or path outside the dedicated project texture directory must fail with an actionable explanation.

## Requirements

### Functional Requirements

- **FR-001** Authors MUST be able to create, list, inspect, rename, edit and remove named texture resources in a dedicated Textures panel. The panel MUST distinguish omitted maps from unreadable files and list the shader definitions using the selected resource. Each resource has a unique, trimmed, nonblank, case-sensitive name, one required base colour image and independently optional normal, roughness, metallic and emissive maps. Authors MUST be able to select or replace each image from the project texture directory and clear any optional map without changing the model or other map choices.
- **FR-002** The project manifest MUST express the shared texture collection, assets-root-relative paths for each assigned map by role (for example `textures/ground/grass.png` for `assets/textures/ground/grass.png`) and named texture references in S-syntax. Every project texture image MUST live inside the dedicated project texture directory `assets/textures/`, including its subdirectories, separate from actor, environment, prop and sky asset images. Image paths outside that dedicated directory, including actor or environment texture files, MUST be rejected. A project with no texture resources MUST remain usable. Definitions MUST reference texture resources by name. A placement continues to reference a shader definition. No image data or placement-specific painting is stored in a shared definition.
- **FR-003** The Shaders panel MUST offer a texture surface alongside the imported surface. Authors MUST be able to choose a named texture, set a positive finite repeat size in metres, and choose PBR or cel lighting independently. An Open in Textures action on a texture surface MUST focus the Textures panel and select the referenced resource in one action. The Inspector MUST identify the effective definition and texture, including inherited selections, and provide access to the shared definition. The editor MUST distinguish changing an image for all referencing definitions from editing a single definition or assigning a placement.
- **FR-004** A texture surface MUST use the resource’s base colour without imported tint. PBR lighting MUST use all assigned maps. Cel lighting MUST use base colour, normal detail and emission while ignoring roughness and metallic. Roughness and metallic maps MUST be standalone linear scalar images sampled from the red channel, not packed into colour or multi-channel textures. Switching lighting MUST preserve every map selection on the shared resource. For omitted maps, use the geometry’s normal, roughness 0.8, metallic 0 and no emission. These defaults are independent of the imported material. Image alpha MUST have no effect on opacity. Imported surfaces, windows and actor shading MUST retain their established behaviour.
- **FR-005** All maps in a resource MUST align and repeat together along the target’s local X and Z axes from its local origin. The shader definition specifies one tile size in metres for both axes, defaulting to one metre. Moving or rotating the surface MUST carry the pattern with it. Scaling the model, part or layer, including non-uniform scaling, MUST change the number of repeats while preserving physical tile size. All maps MUST work without mesh texture coordinates.
- **FR-006** Existing layer, part, standalone prop and material-slot assignment and inheritance rules MUST apply. Texture surfaces are eligible only for opaque static geometry. Actors, window fades, cutouts and blended surfaces are excluded. Validate only submeshes inheriting the choice. Reject known incompatible assignments or shared edits as a whole, identifying the affected use. Where geometry is unavailable, validate on load and diagnose incompatible targets without rewriting authored references.
- **FR-007** A valid assignment, mapping change or shared edit MUST appear on every affected visible surface by the next displayed frame once its image is ready, without a separate apply, manual build or restart. Unrelated placements MUST retain their appearance. Loading or showing a previously unavailable placement MUST use the current resource and definition.
- **FR-008** Each completed resource edit, shader edit or assignment MUST be one undoable and redoable action. Continuous repeat-size adjustment MUST preview live and commit once per gesture. Cancellation restores the prior value. Idle frames, unchanged choices and rejected edits MUST create no history entries or project writes.
- **FR-009** Shared texture and definition changes, including undo and redo, MUST persist automatically with the project. Local assignments MUST enter saved scenarios only on registration. Duplicating a shader MUST retain the same resource reference without moving any uses. Duplicating a placement MUST preserve its selection. The source model and image files MUST remain unchanged.
- **FR-010** Texture use listings MUST include every referencing definition, including unused definitions. Rename MUST rewrite all references atomically. Deletion MUST be refused while any definition references the resource. Deleting an unused resource MUST leave its image file intact.
- **FR-011** Unknown resource names, invalid values, unsupported combinations and invalid paths MUST be rejected before accepting edits or external reloads. External project-manifest reloads MUST validate texture references and image availability against the startup-loaded project texture images without rereading or watching image files. Diagnostics MUST identify the relevant resource, definition or target and reason. A rejected reload MUST preserve the open project, history and external file. A structurally invalid manifest MUST be reported without silently repairing or overwriting it.
- **FR-012** An explicitly assigned but unreadable or missing map MUST identify the resource, role and path in its diagnostic. Only intentionally omitted optional maps receive defaults. An unreadable, missing or out-of-directory image newly selected or changed for a resource MUST be rejected without displacing a working image. Repairs MUST be independent: replacing one map MUST NOT be rejected because another unchanged, already-saved map remains unavailable; each missing map can be repaired separately. If an already saved image is unavailable on opening, the author MUST be able to inspect and repair the retained reference; choosing another readable project image or repairing the file and reopening repairs all affected uses. Affected surfaces MUST use the existing conspicuous diagnostic appearance until repaired. Registration MUST reject unresolved texture uses with their location.
- **FR-013** Every image file in the dedicated project texture directory, recursively including its subdirectories, MUST be discovered, validated and retained as immutable source image data once when the project opens. All readable images in that directory MUST be available for assignment for the whole session without re-reading or watching image files while the project is open. Role-specific preparation for colour/emissive, normal and scalar numeric roles MUST derive from the retained source data without subsequent filesystem access; the same source image may be assigned to different roles requiring different GPU representations. Changes to image files on disk while the project is open MUST NOT alter the running session's textures; they take effect only after the project is reopened. Missing or unreadable images MUST be reported with enough location to repair them, and their references MUST be retained for recovery.
- **FR-014** The role-specific graphics-memory representations required by the project's current texture resources MUST be prepared from retained source data and uploaded when the project opens, then remain resident until the project closes. Selecting another startup-loaded image for a role MUST prepare and upload its role-specific representation from retained source data without filesystem access and keep it resident for the session. No demand-based eviction, pinning or shared GPU residency budget is required for project textures in this feature; project texture graphics memory remains separate from the existing environment residency budget, and existing environment, prop, actor and sky residency behaviour and memory accounting MUST remain unchanged. Switching zones or layers MUST NOT require image-file rereads or graphics-memory uploads after project open.
- **FR-015** A graphics-memory upload failure MUST be reported with the affected resource, role and image path. During an editor change, a failed upload MUST preserve the previous accepted resource, working appearance and history. During project opening, a failed upload MUST present the existing conspicuous diagnostic appearance for affected surfaces and identify the affected resource, while unrelated resources remain usable. During an external project-manifest reload, a failed upload MUST reject the candidate and preserve the previously accepted project, appearance and history.

### Key Entities

- **Project texture directory** — The dedicated directory tree under the project assets root, `assets/textures/`, including its subdirectories, that holds the image files available to the project texture library. Actor, environment, prop and sky asset images are separate and are not project textures.
- **Texture resource** — A project-wide name grouping a base colour image with up to four optional maps for surface detail, roughness, metallic appearance and emission. Multiple shader definitions may share it.
- **Texture surface** — A choice within a shader definition that supplies material properties from a named resource and specifies its repeat size. The definition also selects lighting.
- **Surface assignment** — The existing choice of shader for a placement or material slot, possibly inherited. It determines which shared texture surface applies.
- **Texture use** — A reference from a shader definition to a texture resource, independent of whether a scene currently uses that shader.
- **Startup image state** — The validated immutable source image data retained for every readable image in the project texture directory when the project opens, together with the role-specific prepared and graphics-memory representations required by current resources. Other role representations derive from the retained source data when selected. Retained source data and created representations remain fixed and resident for the session.

## Success Criteria

### Measurable Outcomes

- **SC-001** An author can texture Midori School's Lawn entirely in the editor, register it and reopen it with the same pattern, with zero edits to the source model, image or other parts.
- **SC-002** Over ten metres from the mapping origin along either axis, one- and two-metre settings produce ten and five complete repeats respectively. Doubling only the X scale doubles the X repeat count and leaves the Z count unchanged. On Midori’s non-uniformly scaled Lawn, a one-metre checker tile measures one metre on each side and stays attached during translation and rotation.
- **SC-003** In a scene with two definitions sharing an image and a third unrelated placement, replacing the resource image with another loaded project texture updates exactly the two dependent placements. Changing one definition's repeat size updates only its users. Both lighting choices remain distinguishable.
- **SC-004** Two copies of one mesh simultaneously display different selected images on the same slot. Across hide/show, unload/reload and zone switches, all selected and inherited slots retain the expected appearance.
- **SC-005** With one assigned and one unused definition, use discovery reports both, rename leaves zero stale references, and attempted deletion leaves zero partial changes. Each successful change reverses and reapplies in one step. Four idle frames following each operation add zero writes or undo entries.
- **SC-006** Invalid assignments, broken references, out-of-directory image paths, unreadable replacements and rejected external edits each leave the last valid scene and history unchanged. Repairing a missing saved image and reopening, or choosing another loaded project image, restores every affected surface.
- **SC-007** An author can complete the lawn workflow without leaving the scene to edit files, see each ready change on the next displayed frame, and reverse a continuous repeat-size gesture in one undo action.
- **SC-008** On a PBR lawn without mesh texture coordinates, all five maps align over one tile. Each of the four optional maps can be cleared independently and all five image choices survive a save and reopen.
- **SC-009** With a fixed view and lighting, changing only roughness and metallic leaves the cel appearance unchanged. A patterned normal map changes the cel bands under angled light and an emissive pattern remains visible in darkness. A PBR-to-cel-to-PBR round trip without resource edits restores the original appearance and all five map selections.
- **SC-010** The project texture chooser lists only images from the dedicated project texture directory and never offers actor, environment, prop or sky images. After the project has opened, modifying, adding or removing image files on disk does not change the running session's textures until the project is reopened.
- **SC-011** After the project opens, every readable project texture is immediately selectable and its role-specific representation required by current resources is immediately displayable; switching zones or layers triggers no image-file rereads or graphics-memory uploads, selecting another startup-loaded image for a role derives its representation without filesystem access, and all project texture graphics remain resident until the project closes.
- **SC-012** A graphics-memory upload failure never destroys a previously working resource, appearance or history during an editor change or external manifest reload; during startup it identifies the affected resource, shows the diagnostic appearance only for affected surfaces and leaves unrelated resources usable.

## Assumptions

- This feature builds on Specs 123–125, the existing project shader library, image loading, scenario registration, live editing and shared history. Authors supply image files in the dedicated project texture directory; the bundled school remains unchanged outside a disposable acceptance scene.
- Project texture images are validated once at project open and their immutable source data retained for the session; role-specific prepared and graphics-memory representations derive from that data without rereading source files. Representations required by current resources are uploaded eagerly, and newly selected role representations upload from retained data and stay resident; no external image-change detection, watching, polling or automatic refresh occurs while the project is open. Environments retain their existing budgeted, pinned, LRU residency and accounting (including allowing temporary budget overruns when all remaining resources are pinned); props and actors remain eagerly loaded and unchanged, and project textures follow that eager pattern for now. Demand-based project texture residency, eviction and a shared GPU residency budget are deferred to a later feature.
- Actor, environment, prop and sky images remain owned by their existing asset paths and loaders. Only files under the dedicated project texture directory are eligible for reusable texture resources.
- Each resource supplies base colour and optional material maps. Editable material multipliers, additional mapping modes, per-placement tiling and image editing are deferred.
- Local XZ projection is intended for predominantly horizontal surfaces such as the UV-less school lawn. A repeat size describes one square tile even for a non-square image.
- Future layered surfaces can refer to these same named textures. Texture blending, splat maps, painting tools, intermediate masks, procedural grass, water, runtime shader compilation and new remote authoring tools are outside this feature.
