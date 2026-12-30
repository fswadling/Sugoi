# Contract · Actor library, manifest and editor

## Project format 8

The project root carries the format version, the shared shader library, an optional default actor shader and the scenario library:

- `Version` is exactly `8`. Format `7` and earlier are rejected with an actionable version error.
- `Shaders` is the Spec 124 definition array. Each definition keeps its unique trimmed case-sensitive `Name` and `Composition`, and may carry an optional `ActorSettings` group (`FaceLighting`, `Outlines`):
  - For imported `Cel` without `WindowFade` the group is present in the domain and defaults both choices to enabled. An omitted group or omitted choice in input decodes as enabled; explicit off values survive output. The encoder emits the group for compatible definitions.
  - For imported PBR or any window-fade definition the group is absent and omitted from output. Any explicitly supplied `ActorSettings` group/value on an incompatible composition is invalid and rejected whole, regardless of whether it is all-enabled.
  - Duplicating a definition copies the compatible group. Creating a definition or switching an unsupported composition to eligible cel creates a default-enabled group.
- `DefaultActorShader : string option` names one actor-compatible definition, or is absent/`None`. A present name that is missing or incompatible is invalid and rejected whole. Names are exact, trimmed and case-sensitive, matching existing reference rules.
- `Scenarios` keeps the existing structure. Each `ActorDto` gains `Shader : string option`:
  - `Some name` is the actor's explicit reference to a compatible definition.
  - `None` or an omitted field is an unassigned actor. It is legal in the live scene but invalid in a registered/saved scenario and in a scenario fragment installed into a registered scenario.
- Scenario fragments (`encodeContents`/`tryDecodeContents`) preserve actor `Shader` names structurally. Applying a fragment validates every actor reference and every existing library condition against the current project before changing the registry or manifest.
- The optional actor-settings group and default field round-trip: explicit off values survive save/reload; omitted compatible choices decode enabled; incompatible definitions omit the group; absent default decodes as no default.

### Example shape

```text
[[Version 8]
 [Shaders
  [[[Name ActorStandard]
    [Composition [[Lighting Cel] [Surface Imported]]]
    [ActorSettings [Some [[FaceLighting [Some True]] [Outlines [Some True]]]]]]
   [[Name ActorNoOutline]
    [Composition [[Lighting Cel] [Surface Imported]]]
    [ActorSettings [Some [[FaceLighting [Some False]] [Outlines [Some False]]]]]]
   [[Name Standard]
    [Composition [[Lighting Pbr] [Surface Imported]]]]
   [[Name SchoolGlass]
    [Composition
     [[Lighting Pbr]
      [Surface [WindowFade Imported [[X 0] [Y 0] [Z -1]]]]]]]]]
 [DefaultActorShader [Some ActorStandard]]
 [Scenarios
  [[[Name "Midori School"]
    [Contents ...]]]]]
```

A scenario actor carries its explicit reference as an optional shader field, for example `[Shader [Some ActorStandard]]`; an unassigned live actor carries `[Shader [None]]` or omits the field. The exact option bracket spelling follows the existing Prime record/Option S-syntax; the field names and semantics above are authoritative.

## Actor compatibility and validation

- **Compatible** means exactly: imported cel, no window fade. It is a definition-level property; no asset or geometry load is required to decide it. Compatible cel definitions have the `ActorSettings` group; PBR/window-fade definitions have none and reject any supplied group.
- **Unassigned** (`None`) is legal only while editing a live scene. It renders the diagnostic presentation and blocks scenario registration.
- **Unknown** (name absent) and **incompatible** (existing non-cel/no-fade mismatch) references are errors. Actors never fall back to another definition, to the default, to imported PBR or to imported cel.
- **Default** is valid only when absent or naming an existing compatible definition. Setting a default validates before committing. A later change to the default never assigns existing unassigned actors.
- Every definition, default and actor reference is validated as a whole before mutation:
  - live editing rejects invalid assignments/settings without changing authored state or history;
  - scenario registration rejects any unassigned, unknown or incompatible live actor and leaves the registry/manifest unchanged;
  - registered scenarios and scenario fragments reject any unassigned/unknown/incompatible actor and any invalid default/settings;
  - external reload rejects invalid project data or live/saved reference invalidation before accepting;
  - invalid manifest input is rejected without automatic field removal or fallback;
  - history undo/redo validates its candidate library/default/actor-reference state against current live actors (including gameplay-created actors), the default and saved uses before applying; common history operations return explicit success/empty/refusal outcomes, and an invalidating step is refused with an actionable diagnostic while preserving the scene and both history stacks.

## Uses, rename and deletion

- Uses include:
  - live actors in all present zones (including unloaded/other zones), with origin live, zone, actor identity and Whole scope;
  - saved actors in every registered scenario (including unloaded scenarios), with origin scenario, scenario name, zone and actor identity;
  - the project default designation, with project origin and owner "default actor shader".
- Actor usage entries identify the actor name plus a placement ordinal/ref so repeated actor names in one zone remain distinguishable. Diagnostics use the same identity plus scenario/zone context.
- Rename rewrites the definition key and every reference — static layers/props/parts/slots, live/saved actor references, and the project default — atomically in one undo step. It persists library/default/scenarios and refreshes affected actor appearances.
- Deletion is refused while any actor use, default designation or static use remains, reporting the affected contexts. An unused definition deletes and persists normally.
- The default counts as a use for rename and deletion protection even when no actor currently references it.

## Shared edits, conversions and undo

- Toggling face lighting or outlines is a shared library edit: allowed only on compatible definitions, applies to every actor using the definition by the next displayed frame, persists immediately, and is one undo step. Static surfaces are unchanged.
- Editing an eligible cel definition to PBR or window fading:
  - if any live/saved actor or the default references it, the edit is refused whole and the error identifies the affected actor/default contexts;
  - otherwise the editor shows an inline warning before the choice naming that the actor-settings group (both face lighting and outlines) will be removed; this warning is wired into the existing `SurfaceEditor` composition controls and lands with conversion handling in the foundation phase, before actor setting controls or management UI are exposed;
  - accepting commits the new composition with the `ActorSettings` group removed in the same undoable library change;
  - undo restores the original composition and the previous settings group together;
  - a later switch back to eligible cel starts with a default-enabled group.
- A settings-only change or a shared edit to an unrelated definition never changes animation, expression, pose, transforms or physics of actors.
- Continuous shared parameter previews remain as in Spec 124; they never bypass actor/default validation or leave an uncommitted preview after cancel/play/undock/duplicate shortcuts.

## Editor behaviour

- **Actor Inspector**: shows the selected definition name or an explicit unassigned state, the effective face-lighting and outline values and that both come from the shared definition, a selection control listing only actor-compatible definitions, and an "Open in Shaders" action that selects and focuses the shared definition. It labels assignment as editing this placement and distinguishes it from editing all uses. Selecting a compatible definition commits one undoable local assignment; selecting the same value is a no-op. Unassigned actors remain editable and report the diagnostic state.
- **Shaders panel**: lists definitions deterministically; for a compatible cel definition exposes independent Face lighting and Outlines checkboxes; exposes a project default actor shader selector (compatible definitions plus none) and distinguishes the default; shows actor/default uses alongside scenery uses. Minimum project-origin usage formatting and usage-cache invalidation for default changes land with use discovery in the foundation, so opening a default definition never hits an unhandled origin. The minimal default selector lands with US1 actor authoring so the P1 default-switching flow is usable; richer usage/default management UI remains in US3. Controls commit only on actual change and reuse the foundation-level conversion warning/refusal on existing composition controls before the choice. Unsupported compositions do not offer actor-setting controls.
- **Spawning and duplication**: new actors without an explicit selection receive an explicit reference to the current default when set, otherwise remain unassigned. Duplicating an actor copies its reference exactly, not the current default. Duplicating a definition copies settings without moving uses/default. Cue-created actors follow the default when set, otherwise remain unassigned.
- **Undo/history**: assignment/reassignment, default changes, settings toggles, conversions, duplicate and spawn each produce at most one step. Idle frames and rejected edits produce no history entries and no manifest writes. Undo/redo of library/default/reference-affecting steps is pre-validated against current live actors (including gameplay-created actors not in editor history), the default and saved uses; `tryUndoHistory`/`tryRedoHistory` return explicit success/empty/refusal outcomes with thin unit-returning wrappers retaining existing callers, and an invalidating operation is refused with an actionable diagnostic and leaves both history stacks and the scene unchanged. MCP `undo`/`redo` reports success only for an applied step.
- Actor assignments and their undo/redo stay local and enter the project only when the scenario is registered. Library/default/settings edges persist immediately under the existing library persistence rules.

## Persistence, reload and registration

- The project store snapshot is `(Shaders, DefaultActorShader, Scenarios)`. Startup load transfers all three into gameplay state together. A library or default change/undo/redo writes the combined document using registered scenarios, never live scene edits. A local actor assignment/undo changes no snapshot and triggers no write.
- Registration validates every live actor assignment and existing static conditions before capture; refusal leaves the registry and manifest unchanged. On success the captured actor states include their shader names and persist with the scenario.
- External reload is atomic:
  1. read, decode and validate the project (definitions/settings, default, saved actors, existing scenario rules);
  2. validate live and registered uses against the incoming library/default, deferring nothing for actor compatibility;
  3. reject on any failure — keeping the open project, persistence tracking, live actors and external file untouched;
  4. on success replace library/default/scenarios, refresh affected live actor appearances, clear undo/redo history and active drafts, refresh static surfaces only when composition changes require it or an active static preview/draft must be cancelled, then advance tracking. A settings-only/default/actor-reference reload with no outstanding static preview skips static surface resolution.
- Loading, duplicating, restoring, scenario fork and zone/scene switches preserve actor references. Hidden or other-zone actors resolve new shared values when next displayed.

## Diagnostics

Every actor/default diagnostic names what failed, where possible the scenario, zone, actor placement (including placement identity for repeated names), definition and reason. Cover: unassigned actor at registration, unknown/incompatible actor reference, missing/incompatible default, any actor settings on an unsupported composition, refused conversion naming actor/default uses, refused registration, invalid scenario fragment, rejected external reload, invalid manifest/settings/version, refused rename/delete uses and refused undo/redo that would invalidate a live/gameplay actor or default reference. Valid-but-temporarily-unavailable actor assets do not affect compatibility. No path silently removes or rewrites invalid input.

## Bundled project and fixtures

Add a compatible cel definition (with both actor settings enabled) to the bundled project and designate it as `DefaultActorShader`. Do not change the Midori School layout or add actors there. Use a dedicated test scene/fixture for actor library behavior. Update maintained examples/fixtures and project tests to format 8; format 7 fixtures intended to test rejection remain as negative cases where appropriate.
