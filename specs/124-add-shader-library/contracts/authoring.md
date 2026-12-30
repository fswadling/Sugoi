# Contract · Shader library, manifest and editor

## Format 7

The project root carries one top-level `Shaders` library shared by all scenarios, followed by `Scenarios`:

- `Shaders` is an array of named definitions; each definition has a unique trimmed nonblank name and one `Composition` using the existing Surface S-syntax (Pbr/Cel lighting with Imported or a single WindowFade over Imported). The WindowFade inside vector is the definition's shared default; Imported definitions have no parameters. References between definitions are rejected.
- A `ShaderLibrary` may be empty; definitions may be unused; order is deterministic by name.
- Every environment layer has an explicit `Shader` selection (definition name plus optional layer inside override); every standalone prop has an explicit whole `Shader` selection. Environment parts and slots may select a definition or inherit their parent (part inherits layer; slot inherits part, otherwise layer). Inline compositions are rejected. Missing layer/prop selections are invalid authoring states with diagnostics.
- A slot entry has a material index, an optional `Shader` name and an optional local `Inside` override. A part entry similarly carries an optional part `Shader` and local overrides. Missing names inherit the parent; a scope with an explicit name uses that definition's defaults and its own override independently of its parent, even when names match. Entries with neither a name nor an override are omitted.
- Optional fields preserve inherited/omitted values versus explicit values, including an explicit override equal to the inherited value. Parameters resolve from nearest override up the inheritance chain, stopping below an explicit shader selection.
- Format 7 is the only reader. Reject version 6 and earlier, unknown definition references, duplicate names, invalid vectors, invalid slot indices, unsupported compositions and nested fades with actionable context.
- Scenario fragment codecs (`encodeContents`/`tryDecodeContents`) preserve references and overrides structurally; applying a fragment validates references against the open project's library.

### Example shape

```text
[[Version 7]
 [Shaders
  [[[Name "Standard"]
    [Composition [[Lighting Pbr] [Surface Imported]]]]
   [[Name "SchoolGlass"]
    [Composition
     [[Lighting Pbr]
      [Surface [WindowFade Imported [[X 0] [Y 0] [Z -1]]]]]]]]]
 [Scenarios
  [[[Name "Midori School"]
    [Contents ...]]]]]
```

A layer selects `[Shader "Standard"]`; a part/slot inherits it by omitting `Shader` or selects `[Shader "SchoolGlass"]`; a local direction override is `[Inside [Some [[X 1] [Y 0] [Z 0]]]]`. A part or slot can therefore carry `[Shader [None]]` plus inside override without repeating its parent shader.

## Library validation and use discovery

- Names are trimmed, nonblank and unique with exact case-sensitive comparison; blank or duplicate names are refused with the offending definition named.
- Validation of definitions, assignment references, parameter compatibility and target eligibility happens before mutation. Invalid project data leaves the open project's library, scenarios and live scene intact.
- Uses are computed from live layers, props and layer-owned part/slot entries in all present zones (including unloaded layers and unresolved/missing/ambiguous targets) and every registered scenario (including unloaded scenarios). Each use identifies definition, origin, scenario/zone context, owner and Whole/slot scope. Inheriting parts/slots count through their parent reference.
- Rename rewrites the library key and every reference in registered scenarios and live zones (layers, props, parts, slots) atomically; one undo step restores everything. Deletion is refused while any use exists and reports the uses; an unused definition deletes successfully.
- A shared edit is refused as a whole if it would invalidate an explicit override readable from saved assignment data or a currently known/resident target's eligibility. Targets whose layout is unavailable are validated when the layout loads; reference and override values are retained until then.
- Fade eligibility is evaluated over the effective assignment scope: mixed layers/parts/props are eligible when at least one covered submesh supports the fade; only eligible `Gltf.Blend` submeshes receive it, opaque/masked submeshes retain the selected lighting, independently overridden children are excluded from the parent's eligibility calculation, and an entirely opaque/masked known target rejects a newly introduced fade.
- External reload is atomic: read → decode → validate project → validate live and registered uses (references, overrides and known targets) → accept or reject → only then advance persistence tracking. A rejected reload is reported, keeps the open project and persistence tracking unchanged, and must not cause a later save to overwrite the external edit. A successful reload replaces library/scenarios, refreshes live resolutions/diagnostics, and clears undo/redo history and active drafts. Scenario registration through editor and MCP validates every mandatory layer/prop selection and reference before capture, refuses incomplete/unknown-reference scenes without changing the registered scenario or manifest, and still accepts valid references to temporarily unavailable geometry.

## Editor behaviour

- The Shaders panel lists all definitions deterministically and supports create (starting from Imported + Pbr; wrapping a fade uses canonical default `(0, 0, -1)`), inspect/edit using the shared recursive composition editor, duplicate (new unique name, no placements), rename (updates all references), delete (usage refusal) and shared default conversion editing/flip.
- The Inspector (including layer selection) chooses definitions for layers, props, parts and slots, displays the effective definition and value sources (definition default, layer/part/whole override, slot override, inherited from parent), supports local parameter editing/flip/reset and direct shared-definition access. Editing inherited values creates only local parameter overrides; clearing the last override on a part/slot restores inheritance; resetting an explicit parameter returns to its source without changing shader selection.
- Switching a layer/part/prop shader or clearing a part/slot explicit shader selection identifies incompatible overrides with an inline warning before the click; the choice commits immediately (no confirmation step) and the change plus removals are one undo step. Compatible overrides and independently selected child scopes are preserved; a layer or standalone prop selection cannot be cleared and a part/slot with neither selection nor overrides is removed.
- Continuous parameter drags (shared definition defaults and local layer/part/slot/whole overrides) update visible affected uses on the next displayed frame through the resolver while dragging, without adding history or persisting; release commits one undo step and a library release persists immediately. Invalid intermediate values are not rendered and remain reported.
- Library edits are visually distinct from placement edits. The live scene is the only preview; editing an unused definition leaves the scene unchanged. No author-visible program list is shown.
- A committed library edit (including undo/redo) persists automatically. Local assignments (including layer selections), overrides and parameter edits, including their undo/redo, remain in the live scene and enter the project only when the author registers the scenario. Registration captures the current live zones without capturing unrelated scenarios.
- An unresolved shader assignment (unselected layer/standalone prop, or a part/slot whose inheritance chain resolves no valid definition, or unknown reference) is shown with the engine-owned conspicuous diagnostic presentation and a diagnostic; validly inheriting parts/slots without a selection or with only parameter overrides are not diagnostic states and inherit normally. It never silently falls back to imported PBR.

## Diagnostics

Every diagnostic identifies the definition and reason, plus scenario, zone, owner, Whole or slot and expression path where applicable. Cover invalid definitions, duplicate/blank names, unknown references, invalid parameters, invalid slot indices, unresolvable layer/prop selections and inherited part/slot chains, incompatible targets, refused library edits/deletions, refused invalid scenario registration, invalid reloads and incompatible reload history clearing. Missing targets retain references, report when their layout is available and recover when resolved.

## Bundled conversion

Convert `project.manifest` directly to format 7: create an ordinary imported-PBR definition and a shared SchoolGlass definition; select the ordinary definition explicitly on every environment layer and standalone prop; convert the 196 existing window assignments to SchoolGlass with explicit parameter overrides; leave ordinary environment parts inheriting their layer rather than adding 4,518 per-part selections. Preserve all target keys, motions, scenarios, cues and unrelated staging. Update fixtures and tests to verify the original fade targets and directions, layer inheritance, two save/reopen cycles, explicit vs inherited values and recovery of a missing target.
