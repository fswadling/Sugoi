# Contract · Resolution, rendering and program discovery

## Definition-to-technique resolution

1. Resolve the effective shader definition for each placement/submesh: slot explicit definition → part explicit definition → layer definition for environment parts; standalone props use their required whole definition; slots may select their own definition. An absent layer/prop selection or unknown reference is invalid.
2. Resolve the effective composition by choosing the inside override from nearest scope up the chain, stopping below an explicit shader selection: slot → part → layer → definition default for environment parts; slot → whole prop → definition default for standalone props. A scope with its own definition uses only its own override then that definition's default. Definitions without a fade have no parameter; an override on such a definition is invalid.
3. Reject unknown definition references and invalid parameters. The invalid scope keeps its authored reference/value, reports a diagnostic and renders the engine-owned diagnostic presentation; no neighbouring definition or placement is selected. A part without a shader and a valid layer definition, a slot without a shader and a valid parent, and a parameter-only override on a valid parent inherit normally and are not diagnostic states.
4. Use the existing Spec 123 eligibility rules over the effective assignment scope: lighting remains; a fade is eligible only on `Gltf.Blend` submeshes; a mixed layer/part/prop is eligible when at least one covered submesh supports the fade, with eligible submeshes receiving the fade and opaque/masked submeshes retaining the selected lighting; independently overridden children are excluded from the parent eligibility calculation; an entirely opaque/masked known target rejects a newly introduced fade; ineligible target/slot scopes report diagnostics; invalid bounds clear the window enabled flag without changing the technique.

## Missing/invalid shader presentation

An unresolved layer/standalone-prop selection (or unknown reference) resolves to an engine-owned diagnostic technique and conspicuous fixed diagnostic material (for example magenta) covering the affected geometry, so authors can see and select it. A validly inheriting part or slot with no selection, or a parameter-only override with a valid parent, is not unresolved and renders the parent definition normally. The diagnostic presentation is independent of the project library, never selectable as a definition, never counted in the library-derived required-program set, and must never fall back to `StaticPbr`/imported PBR success. It reuses the existing static pipeline path with a fixed material override; no new project shader source or effect is introduced.

## Techniques and pipelines

- Valid definitions use only the four static combinations from Spec 123: PBR/Cel × Imported/WindowFade. Resolve to the same `StaticPbr`, `StaticCel`, `StaticWindowPbr`, `StaticWindowCel` techniques (plus the engine diagnostic technique).
- Reuse the existing 18 static pipelines (six program/blend combinations × three cull variants), `SurfaceBinding` 128/144-byte upload and sampler policy, `StaticMesh.drawInstanced`, and the existing shared GLSL includes and checked-in SPIR-V binaries.
- `ResolvedEntry` keeps the existing technique plus generic `SurfaceInstanceData` (window local bounds min/enabled, max, inside direction); the window resolver remains the only code that interprets those vectors.
- Actors retain the fixed skinned `Cel + Imported` default, face adjustment, outline and cutouts; the library does not add actor selections.

## Program-set query

`ShaderLibrary.requiredPrograms` is a pure deterministic engine-side query over definition compositions. It returns every distinct static technique a definition can resolve to:

| Definition composition | Required techniques |
|---|---|
| PBR + Imported | `StaticPbr` |
| Cel + Imported | `StaticCel` |
| PBR + WindowFade | `StaticWindowPbr`, `StaticPbr` |
| Cel + WindowFade | `StaticWindowCel`, `StaticCel` |

A fading definition requires its base-lighting technique because opaque/ineligible submeshes omit the fade. The result is independent of definition names, duplicates, placements, defaults, directions and camera; a library containing only a fading definition returns two techniques. The engine diagnostic technique is fixed infrastructure and excluded from this library-derived set. It is used by tests/future compilation; no manifest field or author UI stores/displays it.

## Lifecycle and performance invariants

| Event | Required rendering/lifecycle behaviour |
|---|---|
| Attach/activate/relink/source revision | Build the placement-owned resolved slice from layer/part/prop assignments and the current library. Missing/ambiguous targets keep authored references and report once per change; missing definitions use diagnostic presentation. |
| Local edit or parameter override/flip | Validate before mutation; update only the edited scope and inheriting children; mark affected batches dirty; one undo step. |
| Continuous local or shared parameter drag | Transient valid values update affected resolved slices/batches on the next displayed frame without authored-state/history/persistence changes; release commits one undo step (library release persists); undo restores original appearance. |
| Shared definition edit | Validate overrides and known/resident targets (live + registered); on success update every live use (including layer-inheriting parts) by the next displayed frame, mark affected batches dirty, and persist. Unloaded/layout-unavailable uses resolve when next available. |
| Rename/delete | Rename updates all references (layers/props/parts/slots + scenarios) and resolutions atomically; delete never leaves a resolution referencing a removed definition. |
| Library undo/redo | Restore exact prior library/references and refresh affected live slices; library edits persist. Local undo/redo stays local until registration. |
| External reload | Atomically validate against registered scenarios and live references/overrides/known targets; invalid/rejected reload leaves open project, rendering and persistence tracking unchanged and the external file untouched (no later save overwrites it). Accepted reload refreshes live slices/diagnostics, clears undo history/drafts, then advances persistence tracking. |
| Register scenario | Snapshot live zone references/overrides into the scenario registry and persist with current library; do not change live resolutions. |
| Camera movement, pose change, unchanged view | Reuse cached slices; no library resolution, expression work or instance rebuild/upload attributable to shader selection. Preserve the 600-frame warmed allocation and no-upload checks. |
| Streaming unload/load/zone switch | Preserve authored references and overrides; tear down and rebuild resources per existing lifetime; resolve when active/resident again. |
| Stale batch registrations | Clearing/replacing layer attachments continues to reset the batch registry; definition edits refresh registrations/slices before reuse so no stale draw groups survive. |
