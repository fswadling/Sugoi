# Phase 1 · Data model

## Authored, library and runtime values

| Value | Fields or alternatives | Invariants |
|---|---|---|
| ActorSettings | `FaceLighting : bool`, `Outlines : bool` | Defaults both choices to `true`. The settings exist only as an optional group on an actor-compatible definition. Face lighting and outlines are independent. Static rendering ignores both. |
| ShaderDefinition | `Name : string`, `Composition : Surface.Composition`, `ActorSettings : ActorSettings option` | Existing name/composition invariants from Spec 124 remain. Actor-compatible iff `Composition.Lighting = Cel` and `Composition.Surface = Imported` (no window fade). Compatible definitions have `ActorSettings = Some settings` (default enabled); PBR and window-fade definitions have `ActorSettings = None` and reject any explicitly supplied settings group. |
| DefaultActorShader | `string option` in project configuration | `None` is valid. `Some name` must name an existing actor-compatible definition. Changing it never changes actor state. Counts as a use for rename/delete/validation. |
| ActorState.Shader | `string option` on the actor's authored state | `Some name` is the actor's explicit named selection; `None` is a legal live unassigned state. No parent selection and no parameter overrides. Registered/saved actors must have a valid compatible `Some name`; live actors may be unassigned and render the diagnostic presentation. |
| ResolvedActorShader | `Definition : ShaderDefinition`, `Effective : Surface.Composition` | Derived (not stored). In this increment `Effective = Definition.Composition` because no actor parameter overrides exist. Only compatible definitions with an `ActorSettings` group resolve. |
| ActorAppearance (runtime) | `Composition : Surface.Composition`, `FaceLighting : bool`, `Outlines : bool`, `Diagnostic : bool` | Stored inline on `ActorRender`, derived from the actor's assignment and current library. `Diagnostic = true` when unassigned, unknown or incompatible; diagnostic never resolves to a library definition. Valid appearances have `Diagnostic = false` and imported cel composition; their pass count is one when outlines are off and two when on. Diagnostic pass count is one. |
| ShaderUse | Existing fields plus actor/default identity | Actor use: origin live or scenario, scenario where applicable, zone, owner containing actor name plus placement ordinal/ref, scope Whole, target status Actor. Default use: project origin, owner "default actor shader", target status Default. Repeated actor names remain distinguishable. |
| HistoryOutcome | `Success`, `Empty`, `Refused of string` | Derived result of an undo/redo attempt, exposed through `tryUndoHistory`/`tryRedoHistory`. Only `Success` changes history/scene; `Empty` is a no-op; `Refused` carries the actionable reason and leaves scene plus both history stacks unchanged. Editor and MCP surfaces report the distinction; thin unit-returning `undoHistory`/`redoHistory` wrappers preserve existing callers without ignored-result warnings. |
| Project format 8 | Root: `Version = 8`, `Shaders`, `DefaultActorShader`, `Scenarios` | Actor DTO carries optional `Shader`; definition DTO carries an optional `ActorSettings` group (`FaceLighting`, `Outlines`) only on compatible cel definitions. Missing group/choices on compatible cel decode enabled; explicit off persists; any supplied group on PBR/window-fade is rejected. Format 7 and earlier are rejected. Whole-project decode validates definitions, default, saved actors and existing scenario rules. |

## Definition validation and actor compatibility

A definition is **actor-compatible** exactly when its composition is imported cel without a window fade. Compatibility is independent of assets, geometry, placements, names, duplicates, the default designation and editor state.

Validation rules:

1. Definition name and composition follow Spec 124 rules.
2. An actor-compatible imported-cel definition has an `ActorSettings` group (default enabled if omitted in input); a PBR or window-fade definition has no group. Any explicitly supplied settings group on an incompatible composition is invalid regardless of its boolean values.
3. The default, when present, must resolve to an actor-compatible definition.
4. An actor reference, when present, must resolve to an actor-compatible definition. Unknown and incompatible names produce distinct actionable errors.
5. Live authoring may leave an actor unassigned. Scenario registration and registered-scenario validation require every actor to be assigned and compatible. External reload validates every live assigned actor and every saved actor against the incoming library/default.
6. Invalid project or scenario-fragment input is rejected whole; no automatic removal or fallback occurs.

## Actor resolution and rendering states

Actor resolution is direct, with no inheritance chain:

1. `Shader = None` → unassigned diagnostic state.
2. `Shader = Some name`, name absent from the current library → unknown-reference diagnostic state.
3. `Shader = Some name`, definition exists but is not actor-compatible → incompatible-assignment diagnostic state.
4. `Shader = Some name`, definition exists and is compatible → actor appearance using its composition and `FaceLighting`/`Outlines`.

| Situation | Registration | Rendering |
|---|---|---|
| Compatible assignment | Accepted | `ActorCel` surface; face treatment follows `FaceLighting`; outline pass follows `Outlines`; pass count is 2 only when outlines are enabled; existing cutouts/pose/expression preserved |
| Unassigned live actor | Refused until assigned | Fixed diagnostic material and fixed diagnostic lighting on existing actor cel pipeline; one pass; no outline; remains selectable/editable |
| Unknown or incompatible live assignment | Refused until repaired | Fixed diagnostic material/lighting; one pass; reference retained; no fallback/default |
| Saved/registered actor unassigned or invalid | Invalid manifest/fragment; rejected whole | Not rendered until a valid project/scene is accepted |

No actor resolution falls back to another definition, the project default, imported PBR or imported cel. Diagnostic visibility is independent of scene lighting. The diagnostic presentation is engine-owned, not selectable as a definition and excluded from required programs.

## Resolution and rendering of settings

- **Face lighting enabled**: existing directional response on submeshes named exactly `"Face"` is preserved (including the established vertical-sun/face-up-down fallback).
- **Face lighting disabled**: `"Face"` submeshes use ordinary cel body lighting from the scene sun.
- **Outlines enabled**: existing outline shell pass runs, including posed silhouette and material cutout masking.
- **Outlines disabled**: outline pass is skipped; the body, face, hair and eye cutout surfaces remain.
- Both settings affect only actor rendering. Static surfaces using the same cel definition render exactly as before for all four combinations.
- Toggling settings never changes actor animation slots, current frame, morph weights, expression, pose, sway, transform, physics, selection or transparency ordering.

## Required shading behaviours

`ShaderLibrary.requiredPrograms` remains a pure projection over every definition, including unused definitions:

| Definition composition/settings | Required techniques |
|---|---|
| PBR + Imported | `StaticPbr` |
| Cel + Imported, outlines off | `StaticCel`, `ActorCel` |
| Cel + Imported, outlines on | `StaticCel`, `ActorCel`, `ActorOutline` |
| PBR + WindowFade | `StaticWindowPbr`, `StaticPbr` |
| Cel + WindowFade | `StaticWindowCel`, `StaticCel` |

The result is the union across all definitions. `ActorOutline` is present iff any actor-compatible definition enables outlines. Face lighting adds no technique. The engine diagnostic presentation is excluded. Names, duplicates, placement counts, defaults, face-lighting value, directions and camera state do not affect the set.

## Ownership and persistence

- `GameplayState` owns the authoritative `ShaderLibrary`, `DefaultActorShader` and scenario registry.
- Each live actor's authored state owns its optional `Shader` name; its renderer owns only the derived appearance.
- The project snapshot is `(Shaders, DefaultActorShader, Scenarios)`. A shared library/default edit or its undo/redo persists immediately against registered scenarios. Live actor assignments and their undo/redo remain local until scenario registration.
- Shader usage discovery includes the project-default origin; the Shaders panel's minimum project-origin formatting and usage-cache invalidation for default changes are part of the foundation, before richer default/usage management UI.
- Scenario capture stores each actor's `ActorState`, including its shader name; restore/fork/duplicate preserve it. The bundled Midori School layout remains unchanged; a compatible cel definition is added and designated as the default, while actor behavior is exercised in dedicated test scenes/fixtures.
- Rename rewrites the definition key, every live/registered layer/prop/part/slot reference, every live/registered actor reference and the project default atomically in one undo step; actor appearances refresh. Delete is refused while any reference or the default remains.
- Startup load transfers `Shaders`, `DefaultActorShader` and `Scenarios` into gameplay state together so the first idle persistence pass cannot overwrite a saved default with `None`.
- External reload validates the incoming project including default and saved actors, then live references/default compatibility, before accepting. Acceptance replaces library/default/scenarios, refreshes affected live actors, clears stale history/drafts, and refreshes static surfaces only for composition changes or active preview/draft cancellation; a settings-only/default/actor-reference reload with no static preview skips static resolution. Rejection leaves everything, including persistence tracking and the external file, untouched.

## Transitions

| Event | Required transition |
|---|---|
| Create/duplicate definition | A compatible cel definition starts with a default-enabled `ActorSettings` group; incompatible definitions have none. Duplicating copies the compatible group. Duplicating does not move uses or change the project default. |
| Toggle definition actor setting | Allowed only on compatible definitions; one shared library edit and one undo step; persists; refreshes all live actors using that definition by next frame; concrete values must change before committing so idle controls do nothing. |
| Edit compatible cel to PBR/window fade | If any actor or the default uses it, refuse whole and name affected uses. Otherwise show an inline warning naming that the actor-settings group will be removed; accepting changes composition and removes the group in one undoable library edit. Undo restores composition and the previous settings group together. |
| Edit PBR/window fade to compatible cel | A default-enabled `ActorSettings` group is created. |
| Change project default | Validate name is compatible (or clear); one undoable project-level edit; persists; existing actors/duplicates/saved actors unchanged; setting a default does not assign unresolved actors. Undo restores prior default without changing actors. |
| Create actor without explicit shader | Use designated default as an explicit `Some name` when set; otherwise `None`. One creation step. |
| Create actor with explicit shader (MCP/authoring) | Validate unknown/incompatible before any change. Compatible explicit name overrides default. Success is one creation step. Rejection changes no scene, history or persistence. |
| Assign/reassign actor | Validate compatible definition, update `ActorState.Shader` and renderer appearance, one undo step. Local; enters manifest only on registration. Same value is a no-op. |
| Duplicate actor | Copy `ActorState` including `Shader`; renderer appearance resolves immediately; one creation step. |
| Cue/gameplay-created actor | Follows the current default when set; otherwise unassigned. No retroactive default change for existing actors; it is not an editor-history step, so later undo/redo validates candidate library/default/reference state against it. |
| Rename definition | Rewrite live/saved actor references and default with library key atomically; refresh actor appearances; one undo step; persist library/default/scenarios. |
| Delete definition | Refuse while actor/default (or scenery) uses remain, naming contexts; delete unused, persist. |
| Shared edit affecting actor definition | Validate affected actor/default uses; refresh matching live actors' appearance only; no renderer rebuild; persist. Unrelated actors untouched. |
| Library preview (shared parameter drag) | Preview only valid values on static resolution as in Spec 124; actor-invalidating transitions remain refused; restore committed library/appearance on cancel. |
| Register scenario | Validate every live actor has a valid compatible assignment and existing static conditions; refuse unassigned/invalid whole; on success capture actor states with references and persist. |
| `set_scenario_contents` / scenario import | Decode structurally, validate all actor references/default-independent uses against current library, refuse invalid whole without changing scene/registry/manifest. |
| External reload | Atomic read → decode/validate project/default/actors → validate live and saved uses → reject with no change, or accept replacing library/default/scenarios, refreshing affected actors, clearing history/drafts, and refreshing static surfaces only for composition changes or active preview/draft cancellation; settings-only/default/actor-reference reloads skip static resolution when no static preview requires restoration. |
| Undo/redo | Restore exact prior actor assignment, default, library value/settings and references only after validating the candidate state against current live actors (including gameplay-created actors), the default and saved uses. Return an explicit `HistoryOutcome`: success applies and updates actor appearance while preserving renderer runtime state (clips, pose, morphs, physics); empty history is a no-op; refusal reports the invalidating reason and leaves the scene plus both history stacks unchanged. MCP reports success only for `Success`.
| Layer streaming, zone switch, scene load, scenario fork/restore | Preserve actor shader names; resolve appearance when occupied; hidden/other-zone actors resolve new values when next displayed. |
| Idle frame | No history entry, no library/default/scenario replacement, no manifest write. |
