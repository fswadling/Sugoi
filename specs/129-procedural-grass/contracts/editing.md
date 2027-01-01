# Editing contract — Spec 129

## Shared shader editor (grass effect)

`SurfaceEditor` (used by the Shaders panel and inherited by the definition editor) provides
distinct grass operations:

| Operation | Behaviour |
| --- | --- |
| **Enable grass** | Render grass using the current settings. On a plain imported/project shared surface this is a direct atomic conversion to a layered surface with the existing base (`ImportedBase`, or `ProjectBase` for a project texture), `Grass.defaultEffect` and **no added channel declarations** (it must not reuse `initialLayered`'s implicit Red declaration). |
| **Disable grass** | Set `Enabled = false`: stop rendering and retain every setting and stored paint. |
| **Remove grass** | Set `Grass = None`, release its channel consumers and preserve stored paint/retained roles. If grass was the only reason the surface was layered (no texture layers, no declarations, no roughness/metallic bindings), convert the expression back to the equivalent `Imported` or `Texture` surface; otherwise keep the layered surface. One undoable shared edit. |

- **Enable/Disable**: a checkbox/summary controls `Grass.Enabled`; first enable creates
  `Grass.defaultEffect` (positive default density, height/width/curvature/variation/wind response,
  max slope 60°, `Surface` colour mode, default tint/custom). Disabling keeps every setting and
  never deletes the effect; removing does not discard stored paint. Removing a grass-only layered
  surface never leaves an invalid layered surface behind.
- **Numerical settings**: rows for Density, Height, Width, Curvature, Variation, WindResponse.
  Each row shows units and permissible ranges (blades/m² 0–400; metres with positive minimums;
  percentages 0–100%) and offers Constant or Painted with a channel picker and two endpoint
  numeric fields (zero-coverage and full-coverage). Descending and equal endpoints are accepted.
  Values are committed through the existing shared-definition undo/preview path; rejected ranges
  report the setting and preserve accepted work.
- **Max slope**: numeric control in degrees with range 0–90, default 60. Changing it does not
  rebuild roots; it changes eligibility at draw time.
- **Colour**: mode selector `Surface | Tinted | Custom`; colour pickers for Tint and Custom.
  The chosen colours are retained when switching modes.

Changing surface kind away from `Layered` while grass is configured is refused with a diagnostic
("remove grass before switching surface") and leaves the definition unchanged; disabling grass
is not sufficient — Removing grass first (or converting a grass-only layered surface) is the
supported path. Creating or editing a layered surface with constant-only grass and no
texture/channel, or with constant Roughness/Metallic bindings only, is allowed; enabling grass on
a plain surface must not introduce an unwanted Red declaration. Removing grass from a surface with
constant scalar bindings keeps the layered surface valid.

All controls edit one shared definition operation; accepted edits update live and registered
uses by the next displayed frame. Undo/redo restores settings and preview state atomically.

## Paint tool and Inspector

- `PaintRoles` exposes grass `Painted` settings as consumers (`GrassSetting`), for PBR and cel and
  whether enabled or disabled. A channel used only by grass is offered by the paint tool, shows
  its label/role/consumers/endpoints in the Inspector and participates in Blend-decrease warnings.
- Grass adds no new paint mode: brush radius/hardness/strength, target coverage for Independent
  channels, erase, stroke locking, cancellation, dirty-region uploads, Undo patches, Reset Paint
  and Retry Load are the existing Spec 127–128 paths. Painting grass channels does not modify
  texture blend coefficients unless they share a Blend channel (existing proportional rules).
- Reading grass bindings at roots is read-only; painting/mixing/erasing one channel updates grass
  on the next displayed frame. Interactive painting is prioritized ahead of background patch
  streaming: patches intersecting the active brush/dirty region are generated/updated using the
  interactive budget, including the first stroke into an entirely uncached/unpainted area; if a
  stroke affects more patches than the interactive budget, its visible/resident portion updates
  next frame and the remainder completes progressively in deterministic brush-distance order ahead
  of background. Shared edits that activate previously skipped/uncached grass (for example
  constant density zero → positive, or enabling grass) follow the same interactive tier and
  progressive distance-ordered completion for their newly non-zero patches. Multiple settings/
  textures may consume one channel. A fully occupied map may
  reuse an existing channel; an undeclared/fifth channel reference is refused without changing
  existing assignments.
- When paint is damaged, the ground keeps the existing diagnostic presentation and grass is not
  drawn; Retry Load / Reset Paint follow existing behaviour and never treat damaged data as
  successfully recovered zero coverage. Missing paint maps are zero coverage with grass zero
  endpoints applied.

## Zone wind editor

`Inspector` gains a **Wind** section beside the zone-level Lighting and Sky sections:

- Direction (degrees 0–360, 0° = +X), Speed (m/s 0–20) and Strength (0–100%, stored 0–1).
- Controls follow the existing light/sky live draft + release commit pattern:
  dragging previews the wind immediately; releasing/leaving commits one `SetWind` command.
- Validation rejects non-finite/out-of-range values with the field and range; cancel/undo/redo
  restore the matching wind settings. Strength 0 is visibly "no motion".
- Wind is per active zone; switching zones shows that zone's wind.

## Global grass quality

`MiscPanel` (game-wide runtime tuning) exposes a `Grass quality` combo `Low | Medium | High |
Ultra`, stored on `GameplayState` (default High) as session/runtime state via direct write, like
the culling/fade controls: no Command, no Undo, no persistence. Changing it updates all zones and
shaders immediately, and returning to the original level restores the original view, paint and
root positions.

## Validation, history and scenario behaviour

- Shared definition edits, assignment changes, undo/redo and external reload validate grass
  through `Surface`/`ShaderLibrary` together with existing role/paint rules. An invalid grass
  edit (range, endpoint, undeclared channel, unsupported surface, incompatible assignment or
  unsafe role conversion/Blend-budget violation involving a grass-consumed channel) is rejected
  atomically with the affected definition/channel/setting and placement identity, and leaves
  definitions, paint, assignments, history and files unchanged.
- `SetWind` is a zone-level undoable command alongside `SetLight`/`SetSkydome`; scenario
  registration captures wind in `ZoneStaging`; staging equality/fork/streaming/playback preserve
  it. Rejected wind edits add no history and change no stored value.
- Paint edits remain patch/history commands; grass settings are part of the shared-definition
  composition command, and paint targets continue to be captured in placement paint commands.
- Duplication, registration, streaming, manifest round-trip and playback preserve zone wind,
  grass settings (including disabled settings) and independent placement paint. Grass root
  lattices are runtime caches rebuilt deterministically and are never persisted.
- External manifest reload of an invalid grass/wind definition reports the affected
  definition/zone and reason, retaining the previous scene, paint and history. MCP validation uses
  the same `Surface`/`ShaderLibrary`/`PaintRoles` functions as the editor.

## Recovery states

- Hidden placement/layer: no grass drawn; paint/settings unchanged; showing it again restores the
  authored distribution.
- Unloaded/inactive/removed placement or asset eviction: grass buffers released; no detached
  grass; restoring/reloading builds the same deterministic root lattice.
- Missing or ambiguous parts: retain paint per existing rules; no grass is invented on unresolved
  parts.
- Damaged paint: keeps `Damaged` reference/reason; damaged state is distinguishable from zero
  coverage; Retry Load/Reset Paint work as before; grass is absent until recovered, and never
  reads damaged payload as zero coverage.
- Unsupported/diagnostic surfaces: no grass; the ground diagnostic material remains visible and
  diagnostics name the affected definition/setting.
