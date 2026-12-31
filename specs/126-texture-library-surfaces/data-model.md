# Data model — reusable texture library and texture surfaces

[Plan](plan.md) · [Spec](spec.md) · [Authoring](contracts/authoring.md) · [Rendering](contracts/rendering.md) · [Image lifecycle](contracts/image-lifecycle.md)

## Authored state

| Value | Fields and invariants | Relationships |
| --- | --- | --- |
| Texture map role | `Albedo` (base colour, required), `Normal`, `Roughness`, `Metallic`, `Emissive` (optional). | Each present role holds one assets-root-relative image path. |
| Texture resource | Name plus one path per assigned role. Name is unique, trimmed, nonblank, case-sensitive and S-syntax round-trippable. `Albedo` is always present. | Many resources may share one image path, including across different roles. |
| Texture library | Immutable ordered map of name → resource, empty by default. Preserves author order on update. | Project owns exactly one library beside `Shaders`. |
| Texture surface | `Expression.Texture (Resource : string * TileMetres : float32)`; resource name nonblank; tile metres finite and positive; default authoring value 1 m. | A terminal of a shader definition. Cannot be wrapped by `WindowFade`. Many definitions may reference one resource. |
| Definition | Existing name, `Pbr`/`Cel` lighting and one expression (`Imported`, `WindowFade`, or `Texture`). Actor settings remain valid only on imported cel. | A definition may reference a texture resource by name; unknown names are rejected. |
| Assignment | Existing optional shader name and parameter overrides on layer, part, standalone prop or material slot. | Resolves through inheritance to a definition, then to its texture resource. No direct per-placement texture override. |
| Project snapshot | Format 9: optional `Textures` library, `Shaders`, default actor shader, registered scenarios. | Local unregistered placements stay in editor state until registration. |

Path rules: forward slashes, assets-root-relative, must start with `textures/` and stay inside
`assets/textures/` recursively; blank, absolute, traversal and out-of-directory paths are rejected.
Paths and names must round-trip through Prime's S-syntax codec. Structural validation does **not**
require the file to exist: a saved missing image remains a retained reference for repair (FR-012).

`Albedo` is the manifest/role name; the editor labels it **Base colour**. Both refer to the required
colour role. Map presence is always explicit: absent/`None` means omitted (use the default), while a
present path that is unreadable is a reported failure, never silently defaulted.

## Derived state and ownership

| Value | Key and payload | Lifetime |
| --- | --- | --- |
| Source image | Canonical assets-root-relative path → immutable decoded pixels (width, height, RGBA8), content revision and readability. | Created once at project open from `assets/textures/`; retained for the whole session; never re-read or refreshed from disk. |
| Unreadable image record | Path → failure reason for discovered/assigned images that could not be decoded or resolved. | Retained for diagnostics and panel display until the project closes. |
| Role representation | `(path, revision, interpretation)` → prepared GPU texture (`Texture.Texture`) and bytes; interpretations `Display`, `Normal`, `Numeric`. Stored in a separate project representation table with its own `ProjectTextureBytes` counter. | Prepared from retained source pixels, uploaded on demand (startup for current resources, editor selection later) and kept resident until shutdown. Shared by resources/roles with the same key. Never counted in existing `Loader.ResidentTextureBytes` or asset `TextureReport`. |
| Resource binding | Resource name → `Ready` binding (albedo + optional map handles, presence flags, normal encoding mode) or `Unavailable` with per-role diagnostic. | Rebuilt on accepted library edits, undo/redo and project replacement; bindings are looked up at draw time by resource name. |
| Resolved surface entry | Existing `Technique` plus `Resource : string` (empty for non-texture) and `InstanceData` (texture tile metres in `Data0.X`). | Rebuilt when the effective definition or assignment changes; an image swap for the same resource does not change it. |

| Startup texture store | Root/asset manager reference, source images, unreadable records, resident representations (separate project table) and bindings. | Owned by `GameplayState`; built at project open after the shared asset manager exists; `ProjectTextures.release` frees store handles, then `Assets.release` frees the project representation table and asset textures at shutdown. |

The store retains raw source pixels for every readable image under `assets/textures/`, not just those
currently assigned. Prepared CPU payloads are temporary and dropped after GPU upload; only the source
image and resident GPU representations persist.

## Transitions

1. **Project open** — discover images recursively under `assets/textures`; resolve containment; decode
   each readable file once; fingerprint bytes; retain source pixels and report unreadable files.
   Decode the manifest (format 9, optional `Textures`). Validate structure, names, duplicate names,
   paths and shader references. For every resource, prepare/upload required role representations; a
   resource whose any assigned map is missing, unreadable or fails upload becomes `Unavailable` and
   renders diagnostically; other resources remain usable. Authored references are never rewritten.
2. **Create or edit resource** — validate the candidate library and only the newly selected/changed
   paths against the retained source snapshot; prepare/upload any new role representation before
   accepting. On success commit one undoable `SetTextureLibrary` step and rebuild affected bindings. On
   failure keep the previous library, binding, appearance, history and manifest. Clearing an optional
   map needs no upload and is accepted independently of other unresolved maps.
3. **Rename** — validate the new name and absence of collision; rewrite every `Texture` terminal in
   the shader library to the new name; commit texture and shader library changes as one undoable
   `TextureRename` step. Uses across all definitions, including unused ones, follow the rename.
4. **Delete** — refuse while any shader definition references the resource, listing blockers. An
   unreferenced resource may be removed without touching its image files; commit
   `SetTextureLibrary`.
5. **Definition edit / assignment** — resolve the candidate across known live/registered uses;
   reject unknown resource names and texture surfaces on ineligible geometry (actors, window fades,
   cutout/blended static surfaces) as a whole with location. Where geometry is unavailable, retain the
   assignment, check at attachment, and diagnose incompatible targets without rewriting authored
   references. Texture surface edits use the existing shader-library/assignment undo steps.
6. **Undo / redo** — restore authored texture/shader libraries or local selections; rebuild bindings
   from the retained store. History never owns pixels, GPU objects or uploads. Undoing to a reference
   that was unavailable at startup restores diagnostic rendering and retained repair state.
7. **External project-manifest reload** — stage and validate the candidate library and references
   against the startup source snapshot; prepare/upload any required representation not yet resident.
   Accept only when all checks and uploads succeed, then replace project state (clearing history per
   existing semantics). On any failure reject the candidate and preserve the open project, appearance,
   history and external file at rejection time. Image files are not re-scanned or watched. The
   existing manifest overwrite policy is retained: local edits persist before polling (local edit
   wins a same-interval race), passive retries do not overwrite a rejected external file, and a later
   deliberate local edit may overwrite it (see `contracts/authoring.md`).
8. **Project close / shutdown** — stop no image watchers (none exist); release store-owned handles
   with `ProjectTextures.release`, then release project representations (separate
   table) and existing asset textures with `Assets.release` before destroying the GPU device. Source
   pixel arrays become collectable with the store; existing loader accounting remains unchanged.
