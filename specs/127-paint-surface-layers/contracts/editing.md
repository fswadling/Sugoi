# Editing and painting contract

[Data model](../data-model.md) · [Authoring](authoring.md) · [Rendering](rendering.md) ·
FR-007–FR-013, FR-016, FR-017, SC-003–SC-005, SC-008

## Target selection and eligibility

- An ambiguous environment part (two live parts in one layer sharing the same name and submesh range)
  is not a unique paint target: painting and paint-target operations are refused with an actionable
  diagnostic for this first implementation rather than sharing one map across both parts.
- The paint target is the current editor selection: a standalone prop or one uniquely resolved
  placed environment part (including parts of linked layers). Selecting a layer, another entity or nothing leaves no paint
  target. Painting never selects, moves or transforms objects; in paint mode viewport selection and
  gizmo drags are suppressed while the paint tool owns left-button drags.
- A target is paintable when its geometry is resident and at least one effective material slot resolves
  to a layered definition (or it already has stored paint for Reset Paint). Layered assignment
  eligibility has already restricted surfaces to opaque static geometry; ineligible targets report
  the reason rather than painting. A target with `Damaged` paint is shown with its diagnostic and
  cannot be painted until repaired or reset.
- The paint controls list:
  - target identity (prop/part and effective layered slots);
  - selectable channels = union of channels enabled in at least one layered slot of the target;
  - for each layered slot: effective definition, that slot's texture for the selected channel, or
    "does not use this channel", together with the warning that slots not using the selected channel
    can still lose coverage in their own enabled channels through proportional replacement;
  - brush radius (positive world metres, default 1), strength (0–100%), hardness (0–100%),
    paint/erase, channel, and pre-creation density (default 32 samples/m; editable only while the
    target is unpainted, read-only once a map exists);
  - map status: unpainted, map dimensions + density, or damaged reference and reason, plus Reset
    Paint whenever a map/damaged reference is stored (regardless of current shader layering);
  - the planned dimensions and any density reduction for the target before first paint.

## Brush footprint, falloff and accumulation

All brush geometry is in target mesh-local XZ, matching the stored map.

- The brush metric uses the target's complete transformed local-XZ basis: for a local displacement
  `(dx, dz)`, compute `w = dx·axisX + dz·axisZ` from the full effective world transform's local X
  and Z axes and measure distance in world space (horizontal ground assumption) against `Radius`.
  Do not divide by independent axis lengths: a part rotated inside a non-uniformly scaled layer can
  produce non-orthogonal transformed axes, and the full-basis distance keeps the circular footprint
  physical in that case.
- For a sample point `p` and normalized distance `t = worldDistance / Radius` from the brush centre
  (or nearest point on the drag path):
  - `t <= Hardness`: falloff = 1;
  - `t >= 1`: falloff = 0;
  - otherwise `q = (t − Hardness) / (1 − Hardness)` and `falloff = 1 − q²(3 − 2q)`.
- Influence = `Strength × falloff`. Zero strength is a no-op. At full hardness the edge is hard out to
  `t = 1`; the full-strength core has physical radius `Hardness × Radius`.
- Each drag frame processes the local segment from the previous valid hit to the current hit; for
  every sample in the eligible footprint transform the segment endpoints and sample point through
  the complete local-XZ-to-world basis and compute the exact minimum world distance to that segment,
  then update `maxInfluence[sample] = max(previous, newInfluence)`. Recompute the sample's four
  weights from its **stroke-start** weights with that maximum using `SplatMap` replacement (paint)
  or erase. Holding still or retracing never compounds; the same path/settings yield equivalent
  coverage across frame rates.
- **Weight quantization**: compute the complete paint/erase replacement in floating point from the
  stroke-start weights before rounding; never round retained coverage and added strength separately.
  For paint use `retained_j = prev_j * (1 − s)` and `result_selected = retained_selected + s`; for
  erase use `result_selected = prev_selected * (1 − s)` with the other channels unchanged. Quantize
  the resulting channel weights together to `0..255`, preserving the `sum ≤ 255` invariant (reduce
  channels deterministically if independent rounding would exceed it). RGBA8's ~1/255 precision may
  make very weak strokes no-ops; a non-decreasing effective strength MUST NOT reduce the resulting
  selected coverage.

## Hit testing, clipping and preview

- Transform the screen ray into target mesh-local space and ray-triangle intersect the selected
  target's loaded submesh positions/indices. Use the same effective world transform as the renderer
  (including part motion/layer placement). Occlusion is tested at the **brush centre only**: the
  selected target is paintable at the cursor when its hit is the nearest visible opaque surface
  under the ray — compare its hit distance against the scene's other visible opaque geometry
  (environment parts and opaque props) so a building, vehicle or neighbouring part cannot be painted
  through at the cursor. A hidden target, an occluded centre hit, or a non-resident target is a miss.
- A valid hit gives the local hit point for the brush centre. A miss (including an occluded centre
  hit) clears the per-stroke last valid hit so a later re-entry starts a new segment and never
  bridges empty space or paints through the occluder at the cursor. **Occlusion is evaluated only at
  sampled cursor positions** (one per displayed frame/input sample), not at interpolated brush
  centres along a drag segment: a fast stroke that jumps across a thin occluder between two valid
  sampled hits can paint underneath it. This is an accepted limitation for this version; frame-rate
  equivalence compares equivalent sampled paths. Footprint samples are not individually
  visibility-tested: the brush footprint may extend beneath neighbouring geometry on the selected
  target; full footprint occlusion is out of scope for this implementation. The brush footprint is
  clipped to the selected target's local XZ map bounds; samples outside the map grid are not
  written. Only the selected part/prop can receive paint; neighbouring parts/props, other
  targets sharing a shader/layer and unlayered slots are never touched.
- Before applying or while hovering, draw the outer footprint circle and the full-strength core at
  the visible hit point on the target's local plane (transformed to world space) in the editor
  overlay. The preview updates immediately when radius/strength/hardness/channel/erase changes;
  settings changes do not modify the project or undo history.
- The in-viewport radius shortcut (`[` decrease, `]` increase) adjusts the radius while painting/
  hovering in the viewport; it is a transient setting change, not an undo step. A zero-width or
  zero-depth target cannot be painted: report why and leave the scene unchanged.

## Stroke lifecycle

1. **Start**: on left press in paint mode with a valid initial hit and an eligible target, capture
   the brush settings (`Radius`, `Strength`, `Hardness`, `Channel`, `Erase`) for the whole stroke.
   Keep the stroke-start map (`None` or the current map) and create a draft when the first effective
   influence exists. If the target has no map yet, plan dimensions from the stored footprint,
   physical scale and density (default 32/m, min 1/axis, longest cap 4096 with proportional density
   reduction); attach the draft map to the target and re-resolve its layered entries to layered
   techniques at first effective hit. Zero-strength/miss strokes create nothing.
2. **Drag**: each frame, if the hit is valid, process the segment from the last valid local hit (or
   the hit itself on start) to the new hit; if invalid, clear the last hit. Interpolated brush
   centres are not occlusion-tested; only the sampled hits are. Update only the changed
   rectangle of the draft map and upload that region to the GPU paint texture so the result appears
   by the next displayed frame. Mid-stroke changes to brush settings/channel/erase update the preview
   but do not alter the active stroke's captured settings.
3. **Complete**: on left release, if any sample changed, commit one `PropPaintSet`/`PartPaintSet`
   history step (map creation `PaintSet`; ordinary stroke `PaintPatch` with exact prior/resulting
   sample bytes) and freeze the draft as the live map, regardless of whether the final cursor
   position is over the target. A pointer release outside the target commits the effective stroke
   already accumulated; a miss only clears the interpolation anchor. Releasing without any valid
   hit/changed sample creates no history entry and no project write. A stroke that did not change
   coverage leaves the target/map as it was (including no map for an untouched unpainted target).
4. **Cancel**: Escape while a stroke is active, explicitly changing selection, leaving paint mode or
   otherwise abandoning the stroke restores the exact pre-stroke map (`None` for a first stroke) and
   discards the draft/influence state, creating no history entry and no project write. Because the
   draft uploaded dirty regions during the stroke, cancellation (and failed-stroke rollback) MUST also
   restore the GPU paint texture from the original stroke-start map or invalidate the entry and force
   a complete restore upload before the next displayed frame, even though the committed map
   reference matches the last uploaded reference. Escape during an active stroke is consumed by the
   cancel; with no active stroke, leaving paint mode is handled before the existing editor
   Escape-to-menu behaviour so paint mode exit is predictable.
5. **Undo/redo**: undo/redo of a paint step restores exact prior/resulting coverage and map
   presence/layout. Undoing the first map-creating stroke removes the map and returns the target to
   the unpainted base technique; redo recreates it with the same origin, extent, resolution and
   coverage. Paint undo changes only the live target and never registered scenario paint; registration
   undo/redo changes only the scenario registry and never live paint.

## Active-stroke interaction policy

While a paint stroke is active (between press and commit/cancel), all editor and MCP entry points
follow the same policy:

| Operation during painting | Behaviour |
| --- | --- |
| Undo/redo | Refuse while the stroke is active; history stacks do not move |
| Scenario registration (editor or MCP) | Refuse until the stroke completes or is cancelled |
| External manifest reload | Suspend external polling for the duration of the stroke; after commit/cancel resume polling and validate the latest file |
| Delete, duplicate, layer/scenario reset, selection or mode change | Cancel the active stroke before executing |
| Any other operation that could capture, replace or invalidate the target or its owning layer/settings (e.g. MCP `setLayerSettings`, collision/material edits, scenario fork) | Cancel the active stroke before executing |

General rule: an active paint draft MUST never enter another command's captured state. Any
operation that could capture, replace or invalidate the target (or the layer/settings record that
owns it) cancels the active stroke first, so no other history command can capture or later restore
the draft. External polling is suspended at its source (`GameplayScreen`, `GameplayState`, `Project`
polling/validation/persistence reconciliation) for the whole stroke — not merely deferred at final
acceptance — and resumes against the latest external file after commit or cancellation. The guard
is checked before MCP requests processed prior to the editor update (`Shell.fs`) and before the
equivalent editor actions. Gizmo drags keep their existing equivalent protection.

## Reset Paint, damage and persistence

- **Reset Paint** is available from the target's Inspector whenever it has stored paint (painted or
  damaged), independent of current shader layering, paint-mode availability or target eligibility. It
  is one undo step: it removes the map/damaged reference entirely, returns the target to the
  unpainted no-map state and allows a new density before the next first stroke. Undo restores the
  previous map (or damaged reference, with its diagnostic if still damaged); redo removes it again.
  Erasing every painted pixel does **not** remove the map/mapping/resolution; Reset Paint is the
  explicit removal action. **Retry Load** is offered only for `Damaged` references; healthy paint
  offers Reset Paint only (a healthy map may be unregistered/in-memory with no payload reference)
  and unpainted targets offer neither action.

  | Paint state | Reset Paint | Retry Load |
  | --- | --- | --- |
  | Unpainted | Disabled | Disabled |
  | Healthy (`Painted of Map`) | Available | Disabled |
  | Damaged (`Damaged of Reference * Reason`) | Available | Available |

- **Unresolved stored environment paint**: environment paint lives in `LayerSettings.PartPaints`,
  including when the matching part no longer exists after a layer reload or re-export, and for
  ambiguous twin parts. The environment layer Inspector lists every unresolved stored entry by its
  stored identity (layer/part key/reference) with its diagnostic and Reset Paint, plus Retry Load
  only when the entry is `Damaged` (same availability table); these recovery actions operate on the
  stored key even without a live target. Painting itself still requires a unique live visible
  target.
- Registration validation refuses while any live/captured paint is `Damaged`, identifying target and
  reason; after reset/repair registration proceeds. **Retry Load** re-reads and validates the
  referenced payload on demand, restores appearance and clears the diagnostic while preserving
  current undo history and unregistered work; no filesystem watcher is introduced. Payload writes
  are atomic and occur before the registration commit; a failed write refuses registration and
  preserves the previous manifest, all previously referenced payloads, live state and history.
  Already-written content-addressed blobs from a failed multi-map attempt may remain unreferenced
  on disk (permitted). A failed stroke (for example a GPU upload failure) restores
  the start state and reports the failure. Missing/damaged payloads on open remain retained with a
  visible diagnostic, render diagnostically and can be recovered by Retry Load (restore payload) or
  Reset Paint.
- Duplicating a placement copies its paint so the copy is independently editable; repainting either
  creates a new map only for that target. Renaming a part moves its part-paint key; deleting a part
  removes its unique key and undo restores it; layer reload/reset/zone round trips preserve entries
  by key and reattach them to matching parts. Source models and project texture images are never
  modified.
