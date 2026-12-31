# Authoring and persistence contract

[Data model](../data-model.md) · [Rendering](rendering.md) · [Image lifecycle](image-lifecycle.md) ·
FR-001–003, FR-006–012

## Manifest

Use project format **9**. `Textures` is an optional collection inside the existing top-level
S-expression; missing `Textures` or `None` decodes as an empty library. Optional map fields may be
absent or `None`; `Albedo` (presented as **Base colour** in the editor) is required. Shader surfaces
encode as `[Surface [Texture <Resource> <TileMetres>]]` and retain existing `Imported` and
`WindowFade` forms.

```text
[Version 9]
[Textures
 [Some
  [[[Name Meadow]
    [Albedo "textures/ground/grass.png"]
    [Normal [Some "textures/ground/grass-n.png"]]
    [Roughness [Some "textures/ground/grass-r.png"]]
    [Metallic [Some "textures/ground/grass-m.png"]]
    [Emissive [Some "textures/ground/grass-e.png"]]]]]]
[Shaders
 [[[Name Ground]
   [Composition [[Lighting Pbr] [Surface [Texture Meadow 1.5]]]]]]]
```

- Resource names follow the same trim/control/`##`/S-syntax round-trip rules as shader names; they are
  unique and ordinal (“case-sensitive”). `TextureLibrary` validates duplicates and emits the failing
  field and name.
- Tile size is a finite positive float; reject zero, negative, NaN and infinity on decode and on
  every edit. The authoring default is `1.0`.
- Encode/decode tests cover this example, an empty texture library, quoted paths with spaces, missing
  optional maps and omitted `Textures`. Update the bundled `project.manifest` to format 9 and update
  test helpers/fixtures that construct a `Project` or call `Project.encode`/`decode`.
- Reject unsupported versions explicitly; there is no migration from older projects beyond updating
  the bundled manifest.

### Path rules

Paths are assets-root-relative with forward slashes. The prefix is `textures/` and the resolved full
path must stay inside `<project>/assets/textures/` including subdirectories. Store
`textures/ground/grass.png` for `assets/textures/ground/grass.png`; never an absolute path, `..`
segment or a path under `actors/`, `environments/`, `props/` or `skies/`. Reject before acceptance:

- blank paths and paths with control characters;
- absolute/rooted paths, backslashes, `.`/`..` segments and paths escaping the assets root or the
  `textures/` subtree (including escape through a link after resolution);
- text that cannot round-trip through Prime's symbolic S-syntax.

A path can be syntactically valid and still be absent or unreadable; that is handled by the
[image lifecycle](image-lifecycle.md) and does not invalidate the saved resource record.

## Startup and external validation

Decode and validate the texture library before checking shader references. Reject:

- duplicate resource names or invalid names;
- paths outside the allowed directory;
- unknown texture references in **any** definition, including unused definitions;
- texture surfaces nested inside `WindowFade` or used by actor-eligible definitions;
- invalid tile sizes;
- unknown shader references and invalid existing definitions/assignments.

A structurally invalid startup file remains untouched and blocks automatic persistence of a
fallback (existing project policy). An external candidate must pass the same structural validation
plus reference and image-availability checks against the startup image snapshot before replacing live
state. Include the texture library in the `sugoi://project` resource output and enforce the same
eligibility/registration rules in existing scenario commands. Do not add a new MCP texture-editing
API.

## Editing

- **Textures panel** (`editor/TexturePanel.fs`, docked alongside the Shaders panel; add it to the dock
  layout and panel cycle order):
  - lists all resources by name; create with a reuseable name buffer;
  - for the selected resource shows five labelled rows — **Base colour** (required), **Normal**,
    **Roughness**, **Metallic**, **Emissive** — each with an image chooser restricted to readable
    images discovered under `assets/textures/`, the stored assets-root-relative path, an optional
    clear action, and status (omitted / ready / missing / unreadable / upload failed);
  - lists every shader definition referencing the resource, including unused definitions;
  - offers rename and delete; delete is refused while any definition references the resource and
    names the blockers; deleting an unreferenced resource leaves image files untouched;
  - shows diagnostics identifying resource, role and path for unresolved maps.
- **Shaders panel / composition controls** (`SurfaceEditor`):
  - offer Imported and Texture surfaces; choosing Texture selects a named resource from the library
    and edits tile metres (positive finite, default 1); PBR and cel remain independent controls;
  - changing a resource image affects every referencing definition; changing tile metres affects only
    the edited definition — label these scopes clearly;
  - provide **Open in Textures** on a texture surface, which focuses the Textures panel with that
    resource selected without changing scene selection; if the library is empty, guide creation
    through Textures;
  - live tile drag previews with transient draft values and commits once on release; cancel restores
    the committed value.
- **Inspector**: show the effective definition and effective texture name (including inherited
  selections) and a navigation action to the Shaders panel/shared definition. Keep assignment on the
  existing shader picker; duplicating a placement copies its selections.
- **Selection/edit paths** (`editor/Selection.fs`):
  - `createTextureResource`, `setTextureMap`/`clearTextureMap`, `renameTextureResource`,
    `deleteTextureResource` validate, stage required uploads, and commit exactly one undo step;
  - resource edits use `Undo.SetTextureLibrary`; rename uses `Undo.TextureRename` carrying both
    texture and rewritten shader libraries;
  - shader definition edits check texture references against the current texture library before
    `ShaderLibrary.tryEdit`;
  - reject incomplete input locally and never create history/write entries for no-ops, navigation,
    invalid proposals or idle frames.

## Eligibility, registration and persistence

- Texture surfaces apply only to opaque static geometry. Reject texture uses on actors, window fades,
  cutout/masked and blended static submeshes. Validate only effective inheritors by existing
  layer → part → slot/prop precedence; check every submesh of a selected slot, including when a
  narrower override is cleared to expose an inherited choice. Preserve existing actor conversion,
  default-shader and inside-override safeguards. Diagnostics include scenario/placement/part/slot and
  reason where available.
- Assignment edits keep existing local/scenario rules: shared texture and definition changes persist
  automatically; local assignments enter saved scenarios only on registration. Duplicating a shader
  keeps the same resource reference and moves no users; duplicating a placement preserves its
  selection.
- Registration (`ScenarioPanel` and the shared validation path used by MCP) must reject unresolved
  texture uses: unknown resources, unavailable/missing/unreadable maps, upload-failed resources, and
  ineligible geometry, with the use location. Registration requires an explicit `Ready` runtime
  binding; a missing status or diagnostic/unavailable resource is not ready.
- Shared edits are preflighted against live and registered scenarios, including inactive uses with
  known geometry; where geometry is unavailable retain the reference, check at attachment and render
  diagnostic surfaces on failure.
- Project snapshots compare the texture library, shader library, default actor shader and scenario
  registry. Rejected external reloads preserve state, history and external bytes at the point of
  rejection. `EditorState.LiveReload` continues to gate external **project-manifest** polling only.
- **Manifest overwrite policy (retained from the existing engine; no stronger protection is
  introduced):** `GameplayScreen` persists local changes before polling for external edits. If an
  external edit and a local texture/project edit occur between polls, the local edit is persisted
  first, updates the tracker, and the subsequent poll sees its own write rather than applying the
  unseen external edit; the local edit wins that race. A rejected external candidate leaves the
  external file untouched and blocks passive write retries (`RetryBlocked`), but a later deliberate
  local edit (texture, shader, scenario or undo/redo) clears the block and may overwrite the rejected
  external file, matching the existing regression test. An external candidate observed before a
  local commit is validated and either accepted (clearing history per existing semantics) or
  rejected under this policy. Tests must cover the local-edit/external-edit race between polls.
- Undo/redo of a texture image change, rename, shader edit or assignment is one step per operation
  and restores the committed binding via the retained startup image store.
