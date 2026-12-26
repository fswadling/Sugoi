# Contract: Panoramic sky inspector controls

**Feature**: `112-panoramic-skydomes` | **Date**: 2026-12-26 | **FRs**: FR-002, FR-003, FR-006,
FR-007 | **User stories**: US2, US3

The active zone's sky controls live in the existing **Sky** section of the Inspector's fallback
subject (nothing selected), beside Lighting. They are shown for environment-less zones as well.

## Mode control

- A combo with exactly `Disabled`, `Procedural`, `Panoramic`.
- Selecting a mode commits one `SetSkydome` step and preserves every inactive field (procedural
  colours, panorama reference, rotation, brightness).
- Selecting `Panoramic` when both the zone's `Panorama` is `None` and it has never had a
  reference does not commit the mode: the picker opens in a transient pending state. The next
  valid panorama selection commits one step with `Mode = Panoramic; Panorama = Some reference`.
  Leaving the picker or choosing another mode leaves the zone unchanged (no step).
- Selecting `Panoramic` when a `Panorama` reference is already stored commits the mode
  immediately (the reference may still be broken; residency reports it per the residency
  contract).

## Procedural controls

- Shown while `Mode = Procedural`: the existing `Zenith Colour` and `Horizon Colour` pickers
  (spec 092). The light-directed sun stays in the procedural shader; there is no sun in panoramic.
- Colour edits preview live and commit one `SetSkydome` step on release (D6 / FR-007).

## Panoramic controls

Shown while `Mode = Panoramic` (or while pending entry without a reference):

| Control | Range / behaviour |
|---|---|
| Panorama picker | A combo over `Assets.Skies` (sorted assets-root-relative references); shows the current reference; a `(none)` state is shown when none is stored |
| Rotation | Bounded drag 0–360°, default 0, one drag = one undo step on release; the committed value is normalized to `[0, 360)` |
| Brightness | Bounded drag 0–2, default 1, one drag = one undo step on release; values outside 0–2 are not accepted |

- Selecting an image from the picker validates the reference before committing (exact 2:1,
  readable). On failure:
  - the previous sky value (mode, reference, rotation, brightness) is unchanged;
  - no undo step is recorded;
  - a transient inline message states the reason and the expected format
    (see [panorama-residency.md](./panorama-residency.md) for the wording).
  On success a valid selection commits one `SetSkydome` step.
- A valid selection on a pending-panoramic entry commits mode + reference together as one step.
- Rotation and brightness drags preview live: while the drag is active the active zone's
  `Skydome` is updated in place (no command per frame); on release a single
  `SetSkydome (zone, before, after)` step is pushed if the final value differs from the value
  before the drag. Returning to the starting value records nothing.
- Changes to zone lighting do not alter the panorama, rotation or brightness, and vice versa.
- Disabled mode shows no controls beyond the mode selector and draws no sky.

## Transient editor state

`EditorState` carries (not persisted, not undoable):

```fsharp
SkyGesture : (string * Skydome.Settings) option   // zone name + value before the live gesture
SkyPickError : string option                      // latest picker rejection for the active zone
SkyPendingPanoramic : bool                        // Panoramic chosen without a reference
```

- `Selection.previewSkydome` writes the active zone's `Skydome` and captures `SkyGesture` once.
- `Selection.commitSkydomeGesture` pushes one `SetSkydome` step if changed and clears the gesture.
- `Selection.setSkydome` (discrete commits) applies and pushes one step; it clears any gesture.
- The gesture/pending/error state clears on zone switch, selection change or when the sky
  section styles change zones, so an in-progress edit can never land on a different zone.

## Editor / gameplay agreement

Both editor and play use the same `GameplayScreen.renderScene` draw selection and the same
`Skydome` mapping, so a matching camera and sky setting produces identical output (FR-007).
