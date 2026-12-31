# Authoring and persistence contract

[Data model](../data-model.md) · [Rendering](rendering.md) · [Editing](editing.md) ·
FR-001–FR-005, FR-008, FR-009, FR-014–FR-017

## Manifest format 10

Use project format **10**. Existing `Textures`, `Shaders`, `DefaultActorShader` and `Scenarios` roots
remain; version 9 and older are rejected (`Project.projectVersion = 10`). A layered surface replaces a
composition's `Surface` using one base and up to four named channel slots:

```text
[Version 10]
[Shaders
 [[[Name Ground]
   [Composition
    [[Lighting Pbr]
     [Surface
      [Layered
       [[Base [ProjectBase [[Resource Meadow] [TileMetres 4.0]]]]
        [Red [Some [[Resource Grass] [TileMetres 2.0]]]]
        [Green [Some [[Resource Gravel] [TileMetres 3.0]]]]
        [Blue [Some [[Resource Mud] [TileMetres 2.5]]]]
        [Alpha [Some [[Resource Leaves] [TileMetres 2.0]]]]]]]]]]]]
```

- `Base` is `ImportedBase` or `ProjectBase` with one project texture use `{ Resource; TileMetres }`;
  the imported base has no repeat setting. Project texture uses carry a nonblank resource name and
  `TileMetres > 0`.
- The four channel fields are exactly `Red`, `Green`, `Blue`, `Alpha`; each is `Some` of one project
  texture use or `None`/absent. Duplicate, unknown and fifth channel input MUST be rejected. Empty
  slots MUST NOT shift later channels. At least one slot must be enabled; clearing the last enabled
  slot is rejected and the author switches to an unlayered surface.
- A layered expression may not be nested in `WindowFade`, and actor-compatible definitions remain
  imported cel only.
- The DTO mirrors the authored record with a fixed `Base` and four optional channel fields. Prime's
  symbolic codec accepts duplicate record fields (last value wins) and silently ignores unknown
  fields, so `world/Project.fs` MUST validate the raw `Symbol` structure of a layered surface before
  conversion into the typed DTO/value: duplicate channel names, unknown extra fields and a fifth
  channel fail decode with an actionable diagnostic. Decode also validates every channel's resource
  and tile reference. Negative manifest tests cover duplicate, unknown and fifth-channel input.

### Paint references in scenarios

Paint is placement-owned and captured with scenario staging:

```text
[Props
 [[[Base ...]
   [AssetId [Some "props/courtyard"]]
   [SubmeshIndex 0]
   [SubmeshCount 1]
   [Surfaces ...]
   [Paint [Some [[Hash "9f2c…"] [OriginX -5.0] [OriginZ -2.5] [ExtentX 10.0] [ExtentZ 5.0] [Width 320] [Height 160]]]]]]]
```

Layer part paint entries appear beside `PartSurfaces` in `LayerSettings`:

```text
[PartPaints
 [[[Name Lawn] [SubmeshIndex 0] [SubmeshCount 2]
   [Paint [Some [[Hash "9f2c…"] [OriginX -10.0] [OriginZ -5.0] [ExtentX 20.0] [ExtentZ 10.0] [Width 640] [Height 320]]]]]]]
```

- `PaintRefDto = { Hash : string; OriginX : float32; OriginZ : float32; ExtentX : float32;
  ExtentZ : float32; Width : int; Height : int }`. `Hash` is lowercase SHA-256 (64 hex chars) of the
  raw payload bytes. The manifest never embeds weights.
- Paint references are metadata only. Missing, unreadable, wrong-length, wrong-hash or invalid-
  metadata payloads are retained as `Damaged (reference, reason)` on opening; they are not silently
  dropped or treated as unpainted.
- Existing project entries with no `Paint`/`PartPaints` decode as intentionally unpainted.

### Payload files

- Location: `paint/<hash>.splat` beside `project.manifest` (the project working directory). Only the
  fixed `paint/` directory is used; source models, `assets/` and project texture images are
  untouched. Hash path components are validated as 64 lowercase hex characters; path traversal is
  rejected.
- Content: exactly `Width * Height * 4` raw bytes in row-major RGBA8 sample order (Red, Green, Blue,
  Alpha; rows from local Z-min upward, columns from local X-min rightward). No padding or header.
- Writes: write to a temporary file in `paint/`, flush/close, then atomically move over the target.
  A payload write failure refuses the causal registration. Individual atomic writes cannot make a
  multi-map registration atomic across files: blobs already written by the failed attempt may remain
  on disk as unreferenced content-addressed files (permitted), while the previous manifest, all
  previously referenced payloads, live state and history MUST remain intact and recoverable. Blobs
  for previously registered versions are never deleted by undo/redo or replacement, so the last
  successful registration remains recoverable.
- Reads: validate file presence/readability, exact length, SHA-256 hash and metadata before creating a
  `Map`. A valid payload is loaded into `Painted map`; failure yields `Damaged` with target/path/reason.
- `Project.encodeWith` is pure (hashing maps for references, preserving damaged references);
  `Project.persistWith`/`saveToWith` ensure required blobs are written before the manifest and keep
  the previous manifest on a manifest write failure. Loading uses a paint loader rooted at the
  project directory; tests may inject an in-memory loader. External reload candidates with damaged
  paint are rejected by validation and leave the open project/history/external file untouched.

## Definition validation and texture references

Reject on decode and every edit:

- layered surfaces with no enabled layers, more than four enabled/duplicate channels, unknown channel
  names, a missing/invalid base, or a layered expression inside `WindowFade`;
- unknown/missing texture resources in the base or any enabled layer, blank/duplicate resource names;
- non-finite, zero or negative tile metres for the base or any layer;
- actor settings on layered definitions or layered definitions selected for actors;
- layered assignments on actors, window fades, cutout/masked or blended static geometry, or a
  placement scope whose effective inheritors are ineligible.

`ShaderLibrary.validateDefinitionWith` checks the base and every enabled layer against the texture
library. Texture use listings, rename rewriting, deletion protection and MCP/editor validation MUST
include every layered base and channel reference; `ShaderLibrary.definitionsUsingTexture`,
`rewriteTextureName`, `textureUses` and `ShaderUses` cover all of them. Unknown references never
rewrite authored references; unavailable geometry retains the reference and diagnoses at attachment.

## Editor authoring surfaces

- **Shaders panel / `SurfaceEditor`**: offer Imported, Texture and Layered surface choices. Layered
  edits a required base (Imported or project texture + tile metres) and four named channel rows
  (Red, Green, Blue, Alpha), each with `(disabled)` or a project texture + tile metres. Provide
  **Open in Textures** on every base/layer resource. Switching to unlayered uses the existing
  Imported/Texture controls; clearing the last enabled channel is refused with an explanation and the
  author switches surface form instead. Every committed composition edit uses the existing shared
  shader-library undo/persist path.
- **Texture panel**: lists layered definitions in `Used by`, rewrites all layered references on
  rename, and refuses deletion while any base or layer reference exists. Editing a resource image
  updates every layer/base using it without changing stored weights. Because affected layer arrays
  are rebuilt transactionally, a replacement array preparation/upload failure (memory, dimensions,
  compression or transfer) rolls back the edit and keeps previous working bindings live with an
  actionable diagnostic; the same rule applies to shared-definition edits, undo/redo and accepted
  external reloads.
- **Inspector**: shows the effective layered base, enabled channels, their texture/tile values and
  each slot's effective definition; keeps existing assignment/inheritance controls. Recovery action
  availability follows the paint state: unpainted offers neither; healthy stored paint offers Reset
  Paint only (Retry Load is disabled because a healthy map may be unregistered/in-memory with no
  payload reference); `Damaged` paint offers Reset Paint and Retry Load. Reset Paint is available
  for any stored paint including unlayered or otherwise ineligible targets. The environment layer
  Inspector also lists unresolved stored `PartPaints` entries (orphaned after layer reload/
  re-export, or ambiguous twin parts) by stored identity with their diagnostic and the same
  availability rules; these actions do not require a selectable live part.
- **Paint controls**: target selection uses the existing scene selection (a standalone prop or
  environment part); channel picker offers the union of channels enabled in at least one layered slot
  and lists per layered slot its texture for that channel or that the slot does not use it, with the
  proportional-replacement warning for slots not using the channel. Brush radius (world metres),
  strength (0–100%), hardness (0–100%), paint/erase and pre-creation density (default 32 samples/m,
  read-only once mapped) persist between strokes without creating undo steps or project writes.

## Registration, undo and recovery

- Registration (`ScenarioPanel`/MCP shared path) requires valid shader/texture/geometry state, no
  `Damaged` paint in live zones or captured contents and no active paint stroke. Registration is
  refused while a stroke is active (editor and MCP paths agree, including requests processed before
  the editor update); external polling is suspended for the whole stroke and resumes against the
  latest external file after completion/cancellation. Any other editor/MCP operation that could
  capture, replace or invalidate the target or
  its owning layer/settings (delete/duplicate, layer/scenario reset or fork, MCP `setLayerSettings`,
  collision/material edits) cancels the active stroke before executing so the active draft never
  enters another command's captured state. Before `SetScenario`, it ensures payload blobs for every
  captured map are written;
  failure refuses registration with the target/reason.
- Registration is one undoable `SetScenario` step. Undo/redo of registration restores only the
  scenario's registered paint (and other captured data) while the live scene keeps its current paint;
  undo/redo of paint strokes changes only live paint and leaves registered paint intact. Reopening
  restores registered values; later local edits, paint undo/redo and automatic shared-definition
  saves do not alter them until re-registration. Scenario staging/fork comparisons use semantic
  paint equality (mapping metadata plus payload identity/bytes with a reference-equality fast path),
  not raw map references, so a pixel-identical map restored by undo does not restage or replace
  staging identities.
- On open, damaged/missing paint is retained with a visible diagnostic and blocks registration of
  unresolved paint. The author may restore the missing payload and use an explicit **Retry Load**
  action (re-read and validate the referenced payload on demand, restore appearance, clear the
  diagnostic, preserve current history/unregistered work, no filesystem watcher) or use Reset Paint
  to discard the damaged reference and start again; Reset Paint is one undo step, allows the next
  first stroke to choose a new density, and returns the target to explicitly unpainted. Retry Load
  is offered only for `Damaged` references; healthy paint offers Reset Paint only and unpainted
  targets offer neither. Unresolved stored environment `PartPaints` entries remain recoverable from
  the environment layer Inspector by stored identity under the same availability rules even when
  their part is no longer live/selectable; painting continues to require a unique live visible
  target. A failed stroke, payload write, registration or manifest save preserves the last valid
  state and reports the failure.
- Source models and project texture images are never modified by painting, registration or recovery.
