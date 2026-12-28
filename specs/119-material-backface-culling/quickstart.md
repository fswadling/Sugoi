# Quickstart: Per-material backface culling

**Feature**: [spec.md](./spec.md) | **Plan**: [plan.md](./plan.md)

Use this guide to validate the feature end to end. Automated checks cover parsing, material
plumbing, facing classification and batch grouping. Interactive checks cover winding, visibility,
pixel rejection, streaming reloads, picking/collision and the school rollout.

## Prerequisites

- .NET 10 target with the available .NET 11 runtime. In this environment use
  `DOTNET_ROLL_FORWARD=Major` for build and test commands.
- SDL3 runtime and the vendored native libraries built in the repository (`native/build.sh` if
  they are stale).
- The Midori School scenario and its eight assets available under `assets/`.
- Blender sources for the school rollout:
  - `~/Models/midori school/Midori School.blend`
  - `~/Models/SchoolPool/MidoriPool.blend`
  - `~/Models/SchoolLayout/Blender/*.blend`
  - `~/Models/Classroom/Classroom.blend`
  - `~/Models/gymnasium/Gymnasium.blend`

## 1. Automated validation

```sh
DOTNET_ROLL_FORWARD=Major dotnet build --nologo
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --logger "console;verbosity=minimal"
```

Expected: the solution builds and the test suite passes. The feature adds or extends coverage in
`test/GltfTests.fs`, `test/AssetsTests.fs` / `test/AssetLoadTests.fs`,
`test/EnvironmentBatchTests.fs`, `test/TestSupport.fs` and `test/TextureCompressionTests.fs`:

- omitted `doubleSided` parses as `false`; explicit `true`/`false` parse; non-boolean values fail
  with path, material index, material name and raw value;
- a malformed asset fails only itself while a neighbouring valid asset still loads;
- the default/unassigned material is single-sided;
- `DoubleSided` reaches `Texture.Material` from the parsed glTF material;
- facing classification is normal for positive determinant, mirrored for negative determinant,
  normal after mirrored-parent + mirrored-child cancellation, and isolated for a collapsed
  placement;
- a mirrored single-sided instance does not change the facing or visibility of sibling instances;
- batch grouping keeps double-sided materials in one group and splits single-sided normal/mirrored
  instances while preserving transparent order, draw counts and steady-state allocation
  behaviour.

## 2. Panel visibility and winding (FR-001, FR-003, SC-001)

1. Build a small test glTF with two adjacent panels: one material with `"doubleSided": false`
   and one with `"doubleSided": true`. Place it in a room or as a prop.
2. Open the scenario in the editor and in play.
3. Look at the panels from the front (the side matching the authored glTF winding). Both panels
   show their authored material and lighting.
4. Move the camera behind the panels. Only the double-sided panel is visible; the single-sided
   panel contributes no visible samples.

If the front view of the single-sided panel disappears instead of the back, the pipeline
front-face convention is inverted for SDL_gpu's viewport. Flip `FrontFace` in
`Gpu.createStaticPipelineWith` in one place and repeat this check; then re-verify the mirrored
case below.

## 3. Default and malformed declarations (FR-001, FR-002, SC-001, SC-003)

1. **Omitted sidedness**: view a prop whose material has no `doubleSided` property from behind.
   The back is hidden (single-sided default), including a non-school prop.
2. **Unassigned material**: a primitive with no material index uses the default material, whose
   back is hidden from behind.
3. **Malformed value**: create a glTF with `"doubleSided": "yes"` (or a number/null) on a named
   material. Load it. The asset fails to load with a message identifying the glTF path, material
   index, material name and raw value; another valid asset in the same scene still loads and
   renders.

## 4. Mirrored and collapsed placements (FR-003, SC-001)

1. Place the single-sided test solids once normally and once with a negative scale axis (a true
   mirror). Walk around both: exterior authored faces remain visible, interior backs remain
   hidden.
2. Combine a mirrored parent and a mirrored child around a single-sided solid. The two reversals
   cancel; the solid behaves like the normal placement.
3. Collapse a placement to zero scale on one axis in a scene that also contains a normal
   instance of the same mesh. The normal instance keeps its facing; the collapsed instance does
   not change its group membership or hide anything.

## 5. Opaque, cutout, blended and multi-material cases (FR-004)

1. Create one object with two materials (one single-sided, one double-sided) and include opaque,
   `MASK` and `BLEND` examples.
2. Check from both sides: each submesh honours its own sidedness; cutouts retain their discarded
   regions; blended surfaces retain their alpha, depth ordering and lighting; emissive areas are
   unchanged.
3. Confirm a single-sided blended pane still blends and sorts correctly against other transparent
   geometry, and a double-sided opaque object still shows both sides.

## 6. Layers, visibility, unload/reload, picking, actors and interface (FR-005, SC-003)

1. Load the Midori School scenario with its layers streamed through proximity.
2. Move near and away from two rooms so they unload and reload twice. Confirm sidedness is
   unchanged and no surface appears or disappears unexpectedly after reload.
3. Toggle a layer's visibility and switch scenarios; hidden/off-screen geometry remains excluded.
4. Select a single-sided object and test picking against a hidden back face; run a collision
   probe/raycast from the hidden-back side. Picking and collision match the pre-feature baseline.
5. Confirm actor rendering (cel-shaded surfaces and outlines) and editor interface behaviour
   (panels, selection markers, gizmos and overlays) are unchanged from the baseline.

## 7. School rollout validation (FR-006 through FR-008, SC-002, SC-003)

1. Reconcile the [material audit](./material-audit.csv) against the current eight exports by asset
   and material name. Record every one of the 409 entries with a disposition in the decision
   record described by [school-rollout.md](./contracts/school-rollout.md).
2. Check each of the 122 candidates: every use is opaque, closed and consistently outward-facing;
   inspect accessible views. Propose the approved set and obtain the author's sign-off before
   touching any source or export.
3. Only for approved materials, set `use_backface_culling` in the maintained `.blend` source so
   the glTF exporter writes `doubleSided: false`; re-export the eight school assets.
4. Reopen the scenario after a fresh export and repeat the matched views. Verify:
   - approved materials are `doubleSided: false` in the export;
   - the 57 mixed-use and 230 other review entries remain `doubleSided: true`;
   - geometry, textures, placement and streaming settings are unchanged;
   - no approved solid loses an intended surface from accessible views.
5. Record any deferred or ambiguous audit match with its reason.

## 8. Rejection and timing evidence (FR-009, SC-004)

1. **Controlled rejection**: view a single-sided panel and a double-sided control from behind.
   The single-sided panel contributes zero visible samples while the control remains visible.
2. **Matched timing**: compare the original double-sided school export against the updated export
   with identical camera positions, loaded rooms, lighting, resolution, display settings and
   driver. Use the library, gym and courtyard views. Warm up, then collect three runs per
   configuration and record median and p95 frame times plus draw/instance counts in a timing
   record.
3. Report the deltas even if they are neutral or a regression. Passing requires demonstrated
   backface rejection with no reproducible frame-time regression; a fixed percentage improvement
   is not required.
4. At least one matched school view must demonstrate reduced backface work on the approved solids
   (visually/through the controlled view above), and the report must separate submitted triangles
   from faces actually rejected — the audit's candidate triangle counts and the
   `SubmittedTriangles` counter alone are not presented as proof of rasterizer savings.
