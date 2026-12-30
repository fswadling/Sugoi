# Phase 1 · Data model

## Authored and library values

| Value | Fields or alternatives | Invariants |
|---|---|---|
| ShaderDefinition | `Name : string`, `Composition : Surface.Composition` | Name is trimmed, nonblank and unique in the library. Composition is one of the four static combinations (Imported or one WindowFade over Imported, with Pbr or Cel). The expression's inside vector is the definition's shared default and is finite and nonzero when a fade is present. No definition-to-definition references. |
| ShaderLibrary | Ordered set of definitions keyed by exact name | Immutable value; deterministic name ordering; may be empty when no selections exist; unused definitions are valid. One library is shared by every scenario and zone. |
| ParameterOverrides | `Inside : Vector3 option` | `None` means inherit; `Some v` is an explicit local override and must be finite and nonzero. Preserved even when equal to the inherited value. Only valid where the resolved definition has a window fade. |
| ShaderAssignment | `Shader : string option`, `Overrides : ParameterOverrides` | A layer or standalone prop must have `Shader = Some name` for a valid selection; an absent layer/prop selection is a diagnosed invalid authoring state. A part or slot may have `Shader = None` (inherit its parent) while carrying `Overrides`. A scope with neither selection nor overrides is absent/removed. |
| SlotAssignment | `MaterialIndex : int`, `Assignment : ShaderAssignment` | At most one entry per material index; index >= −1; sorted in manifest output. `-1` is a real unmaterialed primitive. |
| Assignments | `Whole : ShaderAssignment option`, `Slots : SlotAssignment array` | Owned by a standalone prop or part; layer owns its own assignment separately. Inline compositions are forbidden. A standalone prop requires Whole with a name. A part may omit Whole (inherit layer) or supply only overrides; a part with `Whole.Shader = Some` is independent of the layer. |
| LayerSettings.Shader | `ShaderAssignment` | Required explicit layer selection with optional layer parameter override. Inherited by every part/slot that does not select its own shader. |
| PartSurface entry | `Name`, `SubmeshIndex`, `SubmeshCount`, `Assignments` | Same exact part-key rules as Spec 123: unique in its layer, ordinal trimmed name, nonnegative start and positive count without overflow. Layer-owned for both linked and editable parts; entries are needed only for explicit part/slot overrides. |
| PropState.Surfaces | `Assignments` | Owned by a standalone prop; Whole must select a definition. Part snapshots carry empty/unselected assignments and are not a second owner. |
| ShaderUse | `Definition`, `Origin` (`Live` or `Scenario`), `Scenario : string option`, `Zone : string option`, `Owner` (layer, prop or part key), `Scope` (`Whole` or `Slot N`), `TargetStatus` | Derived, not stored. Includes unresolved/missing/ambiguous targets and unloaded layers/scenarios. A use exists for every layer, part-whole or slot reference naming the definition; inheriting scopes count through their parent reference. |

## Reference and parameter resolution

Environment part resolution:

1. **Definition**: slot `Shader = Some` → that definition; else part `Whole.Shader = Some` → that definition; else layer `Shader = Some` → layer definition. A standalone prop requires its Whole name; a slot may select its own name. An absent layer/prop definition or unknown reference is invalid and diagnosed.
2. **Inside parameter**: stop below an explicit definition selection.
   - Slot with its own definition → slot override → that definition's default.
   - Slot when its part has its own definition → slot override → part override → part definition's default.
   - Slot inheriting the layer → slot override → part override → layer override → layer definition's default.
   - Part with its own definition → part override → part definition's default.
   - Part inheriting the layer → part override → layer override → layer definition's default.
   - Standalone prop → whole override → prop definition's default; slot override → whole override → default.
3. Apply existing Spec 123 fade eligibility over the effective assignment scope: lighting survives; a fade applies only to `Gltf.Blend` submeshes in the rendered scope; a mixed layer/part/prop is eligible when at least one covered submesh supports the fade, with opaque/masked submeshes retaining the selected lighting; independently overridden children are excluded from the parent's eligibility calculation; an entirely opaque/masked known target rejects a newly introduced fade; ineligible target/slot scopes report diagnostics. Whole, part, layer and slot scope eligibility checks remain distinct where applicable.
4. Resolve the same static technique and generic instance vectors as Spec 123. Directions/bounds remain per placement; definitions never own geometry, bounds or GPU resources.

An assignment with an unknown definition or a parameter override on a definition without fade is invalid and diagnosed with definition, scenario/zone, owner, scope, expression path and reason.

## Invalid-shader presentation

A diagnostic presentation is used only when no valid definition can be resolved after inheritance:

| Situation | Result |
|---|---|
| Layer or standalone prop without a shader selection | Diagnostic presentation + diagnostic |
| Part without a shader, valid layer selection | Inherit the layer definition |
| Slot without a shader, valid part/layer selection | Inherit the parent definition |
| Parameter-only override on a valid parent | Inherit definition/values and apply the override |
| Explicit unknown definition reference | Diagnostic presentation + diagnostic |

The presentation is an engine-owned conspicuous fixed diagnostic material/technique, independent of the library, never selectable as a definition, never falling back to imported PBR, and excluded from the library-derived required-program set. Affected geometry remains visible/selectable so the author can assign or repair it.

## Runtime presentation

- **Resolved slice** stays on `EnvironmentRender`, keyed by the placement's submesh range, containing a technique tag and three vec4 instance values. A scope with no resolvable definition after inheritance or an unknown reference uses the diagnostic technique; a missing target/definition never retargets another definition or placement.
- **Technique set** is the pure `requiredPrograms` projection of the library: every distinct `Surface.Technique` a definition composition can resolve to. A fade definition contributes both its window technique and its base-lighting technique because ineligible submeshes omit the fade while retaining lighting: PBR fade → `StaticWindowPbr` + `StaticPbr`; cel fade → `StaticWindowCel` + `StaticCel`; imported PBR → `StaticPbr`; imported cel → `StaticCel`. Names, duplicates, placements, defaults, directions and camera do not affect it. The engine diagnostic presentation is not part of this library-derived set.
- **Draw binding** remains `(vertex buffer, technique, effective mirrored flag)` with shared `SurfaceBinding` policy and existing transparent ordering; the diagnostic technique uses the existing static pipeline with a fixed diagnostic material override. Actors keep the fixed `Cel + Imported` default and outline/face treatment.
- **Live preview** — during a continuous local or shared parameter drag, a transient value updates affected resolved slices/batches on the next displayed frame through the same resolution path, without entering authored state, history or persistence. Release commits one undoable edit (and persists a library edit); cancel/undo restores the previous appearance.

## Ownership and persistence

- `GameplayState` owns the authoritative `ShaderLibrary`; the project store tracks both it and the scenario registry.
- Environment layers own their required shader assignment; props own their required Whole assignment; layer `PartSurfaces` owns part/slot overrides; linked/editable parts share the rules and inherit layer definition when not overridden.
- Prop, layer and layer-owned part assignments are copied into scenario staging on Register; scenario contents are immutable history values.
- Library definitions are never copied into placements or scenarios: scenarios store references by name.
- A definition rename rewrites references in every layer, prop, part/slot, live zone and registered scenario together and updates the library key; one undo snapshot covers all of it.
- Example format 7 stores the top-level library, then scenarios. DTOs encode optional definition names and inside overrides so omitted inheritance and explicit values (including explicit-equal-to-inherited) remain distinguishable. Every bundled environment layer and standalone prop receives an explicit ordinary definition, all 196 window panes select the shared glass definition with explicit parameter overrides, and ordinary environment parts inherit their layer.
- External reload validates incoming library/scenarios against live assignments (references, overrides and known targets) as well as registered scenarios. The operation is atomic: read → decode → validate project → validate live uses → accept or reject → only then advance the persistence tracker. A rejected reload leaves the open project and external file untouched (no subsequent save overwrites the external edit); a successful reload replaces library/scenarios, refreshes live resolutions/diagnostics, and clears undo/redo history and active drafts so no history refers to removed/changed definitions.

## Transitions

| Event | Required transition |
|---|---|
| Decode/create definition | Validate name and composition. Reject duplicates, nested fades, invalid vectors and references between definitions. |
| Edit shared definition | Validate all explicit overrides it would invalidate and every known/resident target (live + registered). Reject as a whole on failure. On success replace the library value, refresh affected live slices/batches (including layer-inheriting parts), persist immediately. Unavailable targets are reported when they next resolve. |
| Rename definition | Reject blank/duplicate names. Rewrite library key plus every reference in live layers/props/parts/slots and registered scenarios atomically; refresh affected slices; persist library and scenarios; one undo step. |
| Delete definition | Gather all uses across live zones (layers, parts, slots) and registered scenarios; refuse with diagnostics while any use remains; otherwise remove and persist as one undo step. |
| Create/duplicate definition | New definition starts at Imported + Pbr; wrapping a fade starts inside at `(0, 0, -1)`. Duplicate copies composition/default under a new unique name with no placements. All persist immediately. |
| Edit local selection/override | Validate reference exists, parameters compatible and target eligible (including layer/part/slot chain). Replace local authored value, refresh its slice/batch; one undo step. Local edits enter the manifest only through scenario registration. |
| Local/layer shader switch or part/slot clear | Identify incompatible overrides inline first; remove them with the change in one undo step. Compatible overrides on inheriting scopes and independently selected shader scopes are preserved. |
| Flip/edit inherited parameter | Create only a local override of that parameter; leave shader selection unchanged. Reset removes the override; clearing the last override on a part/slot removes the scope or restores inheritance. |
| Continuous drag preview | Apply transient valid parameter values to affected resolutions/slices/batches each frame without history or persistence; release commits one undo step; undo restores original appearance. |
| Missing/unresolved target | Keep the reference and override values; report when the layout is available; bind automatically when the target becomes unique and eligible. |
| Missing/unselected definition | Render the engine-owned diagnostic presentation and report; never fall back to imported PBR. A validly inheriting part/slot is not missing/unselected. |
| Layer unload/load, zone switch, source replacement | Preserve layer/part library references and local values; invalidate/resolve slices according to residency as in Spec 123. |
| Undo/redo | Restore the exact prior library/assignment value and references. Library undo/redo persists immediately; local undo/redo remains local until registration. |
| Register scenario | Validate every live layer/prop mandatory selection, reference and mandatory parameter before capture; refuse incomplete or unknown-reference scenes without changing the registered scenario or manifest. Valid references whose target geometry is temporarily unavailable remain registrable. On success capture current live layers/zones into the registry and write project with current library and new registry without unrelated scenarios. |
| External project reload | Atomically read → decode → validate project → validate live/registered references/overrides/known targets → accept or reject; on failure keep the open project and leave persistence tracking and the external file untouched (no later save overwrites it). On success replace library/scenario registry, refresh live uses/diagnostics, clear undo/redo history and active drafts, then advance persistence tracking. |
