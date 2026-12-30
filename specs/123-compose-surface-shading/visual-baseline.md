# Visual baseline · Spec 123 (T002)

Capture is manual on a machine with an SDL3 GPU display and the bundled
`project.manifest`. Keep a separate reference checkout at `18d41ff` and never
open both manifests in the same process.

## Reference scene

- Scenario `Midori School`, zone `start`, 8 layers (Midori School, Art Room,
  Classroom, Gymnasium, Infirmary, School Restrooms, School Library, Midori Pool).
- Recorded at a fixed resolution with identical assets, sun direction, actor
  pose/animation time and display settings for before/after comparison.

## Views to capture

1. Exterior pane distances of 6 m, 6.5 m and 7 m from the nearest pane point,
   measured perpendicular to the pane. Expected fade 0, half and full; both
   finish cases (with and without `PaneFinish`).
2. Interior view of a fading pane (authored opacity) and the dividing plane.
3. Ordinary scenery: textured metal, matte objects, emissive material, cutouts
   and mirrored geometry, with sun and camera moving.
4. Animated actor turning through sunlight (front and back), expressions,
   hair/eye cutouts and outline; then a vertical sun.
5. Mixed glass-and-frame part with the fade modifier removed and restored.

## Status

**Pending — images not captured in this environment.** Image capture requires the
interactive display session and is recorded here alongside camera, sun, actor pose,
frame time and image paths when the implementation reaches T026/T046. Headless tests
cannot establish visual parity; see [quickstart.md](quickstart.md). Run the comparison
against a separate `18d41ff` checkout and never open both manifests in one process.
