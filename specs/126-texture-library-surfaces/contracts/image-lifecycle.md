# Image lifecycle contract

[Data model](../data-model.md) · [Authoring](authoring.md) · [Rendering](rendering.md) ·
FR-001, FR-007, FR-011–015

## Core rule

Project texture images are **loaded once when the project opens**. While the project is open, image
files on disk are never watched, polled, re-read or refreshed. Additions, removals, edits or
corruptions on disk after open affect only the next project open. Role-specific representations
derive from the immutable source data retained at open.

## Open (startup)

1. **Discover** every image under `<project>/assets/textures/` recursively (image extensions as used
   by the sky picker). Produce sorted assets-root-relative paths such as `textures/ground/grass.png`.
   A missing `textures/` directory yields an empty set. Resolve full paths and verify containment
   inside the project assets root's `textures/` subtree; reject escapes/traversal/absolute references.
2. **Decode once** each discovered readable file: read its bytes **once**, fingerprint that exact
   byte array (`TextureCompression.revisionOfBytes`), and decode the **same bytes** through a
   byte-based helper (`Texture.decodeBytes`) rather than the path-reading `Texture.decode`,
   preserving the source extension for format detection (TGA); retain
   width, height and compacted RGBA8 source pixels keyed by canonical path. A decode failure is
   recorded as unreadable with path and reason and reported through `Diagnostics`; it does not abort
   project open. No second read of that file occurs while the project is open; the fingerprint always
   describes the decoded bytes.
3. **Validate the authored library** (format 9, optional `Textures`). Structural errors (invalid
   names/paths/unknown references/tile sizes) follow the project startup policy: report and keep the
   file untouched; do not silently repair it. Missing or unreadable assigned paths are **not** a
   structural manifest error: retain the resource and references for repair (FR-012).
4. **Prepare required GPU representations**: for every resource in the library and every explicitly
   assigned map role, look up the retained source image, derive its role representation from retained
   pixels (`Display` for albedo/emissive, `Normal` for normal, `Numeric` for roughness/metallic) with
   `TextureCompression.preparePixels`, and upload through the separate project representation table in
   `Assets` (tracked by `ProjectTextureBytes`, never `Loader.ResidentTextureBytes` or the asset
   `TextureReport`). Share one representation for identical `(path, revision, interpretation)` keys.
   Omitted optional maps need no representation and use shader defaults.
5. **Bind resources**: a resource binding is `Ready` only when its required base colour and every
   explicitly assigned optional map have retained, readable source pixels and resident GPU
   representations. Otherwise it is `Unavailable` with per-role diagnostics (resource, role, path,
   reason). Ready bindings render on the next frame; unavailable resources render the diagnostic
   appearance for affected surfaces. Unrelated resources remain usable.
6. **Chooser**: unassigned image entries are selectable from the retained source snapshot; selecting
   one derives its role representation. The Textures panel shows assigned paths and per-role status
   without rendering image previews.

The source snapshot includes every readable image in the directory, not only currently assigned ones,
so all readable images are immediately selectable (FR-013).

## Editor changes

| Event | Check and preparation | Failure |
| --- | --- | --- |
| Create resource | Name/path syntax and duplicates; base colour must resolve to a readable retained startup image; prepare/upload any missing role representation. | Reject; keep library, bindings, history and manifest unchanged; report resource/role/path/reason. |
| Replace/select map | Validate only newly selected/changed paths against the retained source snapshot (out-of-directory rejects; unreadable/missing rejects). Prepare/upload that role representation from retained pixels if not resident. | Keep the previous accepted resource, appearance and history; report diagnostic. A later valid change succeeds. |
| Clear optional map | No image read or upload; remove the role and update binding presence. | Clear is independent of other unresolved saved maps. |
| Independent repair | Replacing one missing map succeeds even while another unchanged, already-saved map remains missing/unreadable; the other stays reported. | Only the changed role is gated. |
| Remove resource | Refuse while referenced; otherwise remove library entry only. | Image files remain untouched. |
| Undo/redo | Restore authored libraries; rebuild bindings from the retained store. Reuse resident representations; never decode or read files. | If the restored reference was unavailable, show diagnostic state and retain repair metadata. |

An image-only edit (replacing a map path) changes the authored resource and binding, not the shader
definition resolution. If a new path's representation is already resident (same path/interpretation),
no upload occurs. Prepared CPU payloads are discarded after upload; the retained decoded source is
kept for later derivation.

## External project-manifest reload

`EditorState.LiveReload` continues to gate external `project.manifest` polling (existing behaviour).
A candidate manifest is decoded/structurally validated, its shader references checked, and its
texture map paths checked against the **startup source snapshot**:

- unknown resource names, out-of-directory paths, and paths whose startup image is missing/unreadable
  reject the candidate;
- any required GPU representation not yet resident is prepared from retained source pixels and
  uploaded before acceptance; subsequent validation failure or upload failure rejects the candidate;
- on rejection preserve the previously accepted project, texture bindings/appearance, history,
  external file bytes and do not advance accepted tracking; a later corrected candidate may succeed;
- on acceptance install the candidate texture and shader libraries, rebuild resource bindings, and
  preserve the existing history-clearing semantics of `acceptExternalReload`.

External manifest reload never re-discovers or re-reads image files. The existing manifest
overwrite policy is retained: `persistFrame` runs before polling, so a deliberate local edit
persisted between polls wins that race over an unseen external edit; a rejected external candidate
leaves the external file untouched and blocks passive retries, while a later deliberate local edit
may overwrite it; an accepted candidate replaces project state under existing history semantics (see
[authoring](authoring.md)).

## Failure policy summary

- **Startup missing/unreadable image**: resource/reference retained; affected surfaces diagnostic;
  unrelated resources usable; report path; author can repair the file and reopen or choose another
  startup-readable image.
- **Startup GPU upload failure**: upload success is proven by checking GPU texture and sampler
  creation, staging transfer-buffer creation/mapping and GPU submission (not only the `createFromPrepared`
  call); any stage failure cancels/aborts the batch, releases partial GPU resources and reports the
  affected resource, role and image path; affected resource surfaces use diagnostic appearance;
  unrelated resources remain usable; the process continues.
- **Editor GPU upload failure or invalid selection**: any failed upload stage reports and rejects
  the edit; preserve the previous resource, working appearance and undo/redo history, with partial
  allocations cleaned up.
- **External reload GPU upload/validation failure**: reject candidate; preserve project, appearance,
  history and external file.
- **Registration**: reject unresolved texture uses (unavailable resource/map or ineligible geometry)
  with the scene use location; diagnostics identify resource/role/path/reason.

A skipped upload due to an unsupported format or a zero-sized decoded image is treated as a failed
representation, never an omitted map. Explicitly assigned broken maps are never silently replaced by
defaults; only intentionally omitted optional maps get defaults.

## Shutdown

Call `ProjectTextures.release` from `Shell` before `Assets.release` to free store-owned
representation handles (there are no image workers/watchers to stop). `Assets.release` then
frees the separate project representation table and existing asset textures; ensure all handles are
freed before device destruction. Project representations never enter `Loader.Textures` or
`Loader.ResidentTextureBytes`, so existing asset texture accounting/reporting remains unchanged. The
retained source pixel arrays become collectable with the gameplay texture store. Reference counts
for shared project keys must balance across startup, edits, rejected uploads, undo/redo and
shutdown.
