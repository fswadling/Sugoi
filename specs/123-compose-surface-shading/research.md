# Phase 0 · Surface and lighting decisions

Evidence comes from Sugoi at 18d41ff, the active specification and an isolated Prime round-trip. These are design decisions for implementation.

## 1. Where does composition end?

**Decision.** Maintain a recursive authoring expression and resolve it to a finite set of supported techniques. Separate geometry, sampled properties, optional modification, lighting and secondary draws. Keep actor and static submission independent. Use shared GLSL functions and compile the small set of variants ahead of time.

**Rationale.** Both vertex programs already output world position, normal and UV at locations 0–2. Their inputs differ substantially. Actor morphs, skinning and outline extrusion in `shaders/mesh.vert` have no role in static instancing. Only four static compositions are legal. Each lighting model needs ordinary opaque/mask, ordinary blend and fading blend, with three facing variants each. This bounds the static set at 18 pipelines.

**Alternatives considered.** A shader generator or interpreter would have only one legal unary operation today. A single shader with effect branches would retain the window dependencies. Revisit generation when more supported compositions justify it.

## 2. Which identity is stable enough?

**Decision.** Use the placement plus source material index within its rendered slice. Layer parts use the exact ordinal name and submesh range inside their owning layer. Preserve the default material index −1. Store integer indices, display their meaning and do not silently remap indices.

**Rationale.** `core/Gltf.fs` reads the primitive material with −1 for absence. `world/Assets.fs` carries the index onto `EnvironmentAsset.LoadedSubmesh`. Several primitives can share one material. `world/ZoneTemplate.fs` drops linked part snapshots, while settings survive. The legacy pane key already distinguishes same-range copies with different names.

**Alternatives considered.** A vertex-buffer handle expires on unload. A primitive index gives the wrong editing granularity. Labels need not be unique. A re-export that reuses an index for another material cannot be detected reliably with current metadata. Document the need to review assignments after such a re-export.

## 3. When should resolution run?

**Decision.** Refresh the per-placement resolved slice on attachment, relevant edit or asset change. Use the same slice in registration, counting and filling. Use mesh identity plus technique for binding equality today, with facing as a separate draw key.

**Rationale.** In `world/EnvironmentBatch.fs`, registration precedes fill and covers culled objects. Existing pane selection runs too late. `world/Zone.fs` also marks batches dirty on moving doors. Resolving on every dirty gather would tie authoring work to animation. The immutable loaded submesh fixes all material textures and finish today. The three per-instance vectors do not split groups.

**Alternatives considered.** Per-instance keys destroy instancing. Global grouping by shader breaks glass order. An allocated binding registry adds lifetime management without any independently replaceable draw resources. Expand binding equality if those arrive.

## 4. What must persist?

**Decision.** Write format 6 with inline assignments, a single current-format reader and a directly updated example. Retain unmatched entries as authored data. Reject structurally invalid edits.

**Rationale.** The current reader in `world/Project.fs` accepts versions 1 and 5. Compatibility is explicitly waived. Four Panes blocks in `project.manifest` contain 196 Inside entries. Preserve their owner, range and direction as a multiset, including repeated placements. A standalone F# Interactive probe against the repository’s Prime 11.5.2 assemblies round-tripped the nested assignment in [the authoring contract](contracts/authoring.md) through valueToSymbol, prettyPrintSymbol and scvalue with structural equality. This verifies the proposed value shape only.

**Alternatives considered.** Named definitions and a second persisted pane toggle introduce competing sources of truth. A general migration utility is unnecessary.

## 5. How should edits and failures behave?

**Decision.** Use one recursive editor for both scopes with immutable before/after values. Separate invalid syntax, missing targets and impossible combinations. Keep the last valid edit, diagnose the location, and retry target matching on residency changes.

**Rationale.** `editor/Selection.fs` already commits layer settings through `state/Command.fs`. Standalone props need equivalent history. Deferred layer loading means missing geometry cannot invalidate an otherwise well-formed saved assignment at decode time.

**Alternatives considered.** Mutating shared materials leaks edits across placements. Storing expressions only on live parts loses them on rebuild. Reusing the existing fade checkbox alone cannot show nesting or inheritance.

All planning questions resolved. No new service, package or runtime compiler is required.
