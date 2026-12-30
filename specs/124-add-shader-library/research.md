# Phase 0 · Research

## 1. Definition, reference and parameter model

**Decision.** A shader definition is a unique name plus a complete `Surface.Composition`; the composition's `WindowFade` carries the definition's shared inside-direction default. An authored assignment is a reference to a definition name plus an optional local inside-direction override. Environment layers and standalone props must name a definition; a part may override the layer or inherit it; a slot may override the part effective shader or inherit it (part → layer for environment parts). A scope with an explicit definition uses only its own overrides and that definition's defaults, independent of its parent, even when names match. Parameter precedence is:

- slot with its own definition: slot override → that definition's default
- slot whose part has its own definition: slot override → part override → part definition's default
- slot inheriting layer: slot override → part override → layer override → layer definition's default
- part with its own definition: part override → part definition's default
- part inheriting layer: part override → layer override → layer definition's default
- standalone prop: whole override → prop definition's default; slot override within it

A definition without a fade has no inside parameter. The override record has only an optional inside vector for this release; a future parameter extends the same record.

**Rationale.** This extends the agreed inheritance model upward to the layer so large environments select an ordinary shader once and override only exceptional parts/slots. It preserves the recursive expression and technique vocabulary already used by the renderer while making definitions data rather than repeated expressions.

**Alternatives considered.** Storing full inline compositions on each placement (rejected: breaks sharing and reference checks); storing a separate parameter table keyed by arbitrary names (rejected: only direction is in scope and would add a schema/compiler surface); resolving slot parameter overrides through the whole object even when the slot selects its own definition or through the layer when the part selects its own (rejected by FR-003's independence rule).

## 2. Mandatory selection, layer inheritance and the conversion

**Decision.** Remove the implicit imported-PBR default from authored surfaces and from the runtime resolver. Every environment layer and standalone prop selects a shader definition by name; environment parts and slots inherit their parent definition unless they override it. An unselected layer/prop or unknown reference is an invalid authoring state with a diagnostic and the engine-owned diagnostic presentation. The bundled conversion creates ordinary definitions (for example an imported PBR definition and a shared window-fade definition), selects the ordinary definition on every environment layer and standalone prop, converts all 196 pane assignments to SchoolGlass plus explicit parameter overrides, and leaves ordinary environment parts inheriting their layer. Creating a new environment/prop while no definition exists leaves it unselected and diagnosed until a definition is selected.

**Rationale.** This follows the clarified requirement that a render option must be selected rather than a favoured implicit default while making large environments practical: a layer selects once and its loaded parts inherit; authors override only exceptional parts/slots. Keeping the rule at layer/placement scope gives linked and editable parts identical inheritance.

**Alternatives considered.** Per-part mandatory selection (rejected: 4,518 selections in the bundled scene and every newly imported environment would need attention); a built-in selectable PBR definition (rejected: still privileges one implicit option); passive auto-assignment on load (rejected: hides an invalid state and can silently change appearance).

## 3. Project format and persistence split

**Decision.** Bump `project.manifest` to format 7 with a top-level `Shaders` library plus the existing `Scenarios` library. Assignment DTOs store a definition name and optional parameter override; slots may omit a shader name but still carry an override. Optional fields preserve the distinction between inherited/omitted and explicit values. The codec validates definitions, unique names, composition shape, every reference in registered scenarios and assignment parameter compatibility as a whole; invalid project data leaves the open project intact. Scenario fragment codecs validate structure and preserve references without requiring a library; applying a fragment checks references against the current library.

The project store tracks the written shader library and scenario registry separately (or as one written document snapshot). A committed library edit, including undo/redo, writes the combined document immediately using the registered scenario library (never live scene edits). A local assignment/override/parameter edit or its undo affects only the live scene until scenario registration captures it. Scenario registration through both editor and MCP validates all mandatory layer/prop selections and references before capture; an incomplete or unknown-reference scene is refused without changing the registered scenario or manifest, while valid references to temporarily unavailable geometry remain registrable. External reload is atomic: read → decode → validate the project → validate live and registered uses (references, overrides and known targets) → accept or reject → only then advance persistence tracking. Invalid/live-invalidating reloads are reported and rejected while keeping the open project, persistence tracking and external file untouched (so no later save overwrites the external edit); an accepted reload replaces library/scenarios, refreshes live uses/diagnostics, and clears undo/redo history and active drafts so no history refers to changed/removed definitions.

**Rationale.** The specification deliberately separates shared definition persistence from local scene persistence. Writing the combined document while sourcing scenarios from the registry prevents an unrelated live edit from leaking into the manifest during a library save.

**Alternatives considered.** Saving live zones on every edit (rejected: violates FR-009); keeping the library outside the manifest (rejected: FR-001/FR-009 requires one top-level library shared by scenarios); rewriting only scenario entries on rename without persisting (rejected: references and definition would diverge).

## 4. Reference discovery, rename and deletion

**Decision.** All references are by exact trimmed case-sensitive name. A use is any layer, whole/part or slot definition reference in live placements (all present zones, including unloaded layers and unresolved/missing targets) or in registered scenario staging (including unloaded scenarios). Inheriting parts/slots count through their parent's reference; a parameter-only override has no separate definition reference. Use discovery returns owner, scenario/zone context, scope and resolution status.

Rename rewrites the definition key and every reference in registered scenarios and all live zones (including layers) together as one undoable state-level action, persisting library and scenario changes. Deleting a definition is refused while any use exists, reporting the uses; once no use remains it removes the definition and persists. Definitions may be unused.

**Rationale.** Reference-by-name keeps manifests readable and lets the editor find uses without storing ids. Updating registered scenarios is necessary because local assignments are saved only there, while live zone references must update for immediate rendering.

**Alternatives considered.** Stable generated ids with display names (rejected: less readable manifest, extra identity layer for this scale); lazy rename resolution (rejected: stale references and ambiguous names); refusing rename when used (rejected by FR-006's rename-follows rule).

## 5. Live validation and invalidation

**Decision.** Keep resolution cached per placement as in Spec 123. Fade eligibility is evaluated across the effective assignment scope: a mixed layer/part/prop is eligible when at least one covered submesh supports the fade; only eligible `Gltf.Blend` submeshes receive it while opaque/masked submeshes retain selected lighting; independently overridden children are excluded from the parent eligibility calculation; an entirely opaque/masked known target rejects a newly introduced fade. A committed definition edit validates:
- explicit overrides whose parameter disappeared (for example removing a window fade while overrides exist) — refuse the edit as a whole;
- currently known/loaded targets for composition eligibility — refuse on incompatibility;
- unavailable/unloaded target layouts — accept the edit and report incompatibility when the layout becomes available, preserving the reference.

A placement-local shader switch or clearing a part/slot explicit shader selection commits immediately with an inline warning listing incompatible overrides that will be removed; the switch/clear and removals are one undo step. Switching a layer shader applies the same preservation/removal rule to inheriting parts/slots; scopes with explicit shaders are untouched. After a valid shared definition edit, invalidate and re-resolve every live placement that references it (including layer-inheriting parts) and mark affected zone batches dirty. Camera/pose paths keep using the stored slice and do no authoring work.

**Rationale.** This separates data-known invalidation from geometry that has not loaded, matching FR-007 and FR-010. Cold-path scans over uses are acceptable at the library's scale; the per-frame render path stays allocation-free.

**Alternatives considered.** Eagerly loading all scenarios/assets to validate shared edits (rejected: blocks editing on streaming state and contradicts FR-010); silently dropping incompatible local values on shared edits (rejected by FR-007); re-resolving every placement every frame (rejected by FR-010 and Spec 123's allocation tests).

## 6. Authoring surface, shared composition editor and live drag preview

**Decision.** Extract the recursive composition editor currently inside `editor/Inspector.fs` into `editor/SurfaceEditor.fs`, shared by both the Inspector and a new Shaders panel. The Shaders panel lists definitions in deterministic name order, creates (starting from an imported PBR composition; wrapping a fade uses default `(0, 0, -1)`), inspects/edits, duplicates, renames, deletes, shows all uses and edits the shared inside default. The Inspector (including layer selection) shows the effective definition and parameter values, their source (definition default, layer/part/whole override, slot override, inherited from parent), shader selection controls, local parameter editing/flipping/reset and a direct link to the definition. It distinguishes placement edits from shared library edits.

Continuous parameter gestures keep a draft keyed by definition/parameter path/history or assignment owner/scope/path/history. While dragging, valid intermediate values update the visible affected uses on the next displayed frame through the same resolver/slice/batch path without adding history or persisting; release commits one undo step (library release also persists), and undo restores the original appearance. Invalid intermediate values are not rendered and remain reported. Discrete choices commit immediately. No confirmation dialog is added for incompatible override removal: the inline warning identifies the removals before the click and the command records both.

**Rationale.** One recursive tree implementation avoids drift between the two editing surfaces. Explicit live preview through the resolver satisfies the immediate-feedback clarification for both shared and local edits without turning previews into history or manifest writes.

**Alternatives considered.** Duplicating the expression editor in a second panel (rejected: drift risk); a modal confirmation flow (rejected by clarification B); a separate preview scene (rejected by clarification: the live scene is the sole preview); draft rendering only after release (rejected by FR-008's live intermediate feedback requirement).

## 7. Required shading behaviours

**Decision.** Expose a pure engine-side `ShaderLibrary.requiredPrograms` query returning every distinct static technique a definition composition can resolve to. A fade definition contributes both its window technique and its base-lighting technique because opaque or ineligible submeshes omit the fade while retaining lighting: PBR fade → `StaticWindowPbr` + `StaticPbr`; cel fade → `StaticWindowCel` + `StaticCel`; imported PBR → `StaticPbr`; imported cel → `StaticCel`. The set is deterministic and independent of names, duplicates, placements, defaults, directions and camera. A library containing only a fading definition therefore returns two techniques. No author-visible program list or MCP endpoint is added for this release.

**Rationale.** FR-012 and SC-006 require the set to be derivable from compositions and invariant under editor-only operations; including derived base-lighting techniques prevents a future compiler from missing the program used on opaque submeshes.

**Alternatives considered.** Returning one technique per definition (rejected: missing required base-lighting programs on mixed frames); caching a program table in the manifest (rejected: derivable state and risk of drift); deriving from resolved slices or placements (rejected: direction/placement noise would violate invariance).

## 8. Rendering reuse, actors and missing-shader presentation

**Decision.** Reuse the existing `Surface.Technique`, `Surface.ResolvedEntry`, instance-vector layout, 18 static pipelines, transparent ordering and `SurfaceBinding` policy for valid library compositions. `SurfaceResolver` gains a library-aware composition resolution step before its existing technique/instance construction. Actors continue to use `Surface.actorDefault` (`Cel + Imported`) with face/outline context unaffected; the shader library does not introduce actor assignments.

A scope with no resolvable definition after inheritance — an unselected layer/standalone prop or an unknown reference — renders an engine-owned conspicuous diagnostic presentation (a fixed diagnostic material/technique independent of the project library) so the affected geometry is visible and selectable in the editor; it never falls back to imported PBR and is not a selectable library definition or part of `requiredPrograms`. An unselected part or slot with a valid parent, or a parameter-only override with a valid parent, inherits normally and is not a diagnostic state. The diagnostic presentation uses the existing static pipeline/program with a fixed material override, so no project shader generation is introduced.

**Rationale.** Spec 124 is a library/data and authoring feature over Spec 123's extracted shading. Keeping the renderer seam mostly unchanged minimizes risk, while an explicit diagnostic presentation removes the ambiguity and accidental default appearance of the old `emptyResolved` fallback.

**Alternatives considered.** Retaining `StaticPbr` as an invalid fallback (rejected: reintroduces the implicit default); making missing shaders invisible (rejected: authors need to see/select affected geometry); adding runtime compilation or new shader effects (explicitly deferred in Assumptions).
