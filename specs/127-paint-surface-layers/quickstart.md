# Validation guide — paint surface layers with splat maps

[Plan](plan.md) · [Spec](spec.md) · [Authoring](contracts/authoring.md) ·
[Rendering](contracts/rendering.md) · [Editing](contracts/editing.md)

Use after implementation in a disposable checkout from the Sugoi root. Install the .NET 10 SDK,
native prerequisites (`./native/build.sh`), `glslc`, and an SDL3 GPU-capable desktop. Capture
baseline screenshots of imported PBR/cel, texture surfaces, SchoolGlass window fades and actor
shading at fixed lighting so regressions are visible.

## Build and run

```bash
set -e
export DOTNET_ROLL_FORWARD=Major
./native/build.sh
tmpdir=$(mktemp -d)
trap 'rm -rf "$tmpdir"' EXIT
for shader in layered.vert layered-pbr.frag layered-cel.frag; do
  glslc -Ishaders "shaders/$shader" -o "$tmpdir/$shader.spv"
  cmp "$tmpdir/$shader.spv" "shaders/$shader.spv"
done
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
dotnet run --project Sugoi.fsproj --no-build
```

Expect no shader compile/binary comparison errors, the bundled format 10 manifest opens with existing
definitions/scenarios intact, the new shaders were copied to the output directory, and the Inspector
Paint section exposes Reset Paint whenever stored paint exists and Retry Load only for damaged paint.
along with the existing imported, texture, window, actor, transparent and texture-residency behaviour and
accounting are unchanged.

## Fixtures and automated coverage

Create disposable project material in the working directory:

- an environment with two adjacent opaque courtyard/field parts sharing a layered shader and a
  non-uniformly scaled copy (for target isolation, physical brush diameter and transforms);
- a standalone prop, a duplicated prop, an occluding building/vehicle fixture over a field, a
  hidden part, an ambiguous environment-part pair (identical name and submesh range in one layer)
  and an editable/linked layer pair with a part that can be hidden/reloaded/renamed/removed;
- project texture resources: Grass, Gravel, Mud, Leaves, a project-texture base (Soil), each with
  albedo plus optional normal/roughness/metallic/emissive maps and distinct tile sizes, including
  same-sized normal maps that individually select BC5 and RGBA8 linear, a BC5 project base over
  RGBA8 layer normal maps and the reverse mismatch, and shared sources reused by two differently
  tiled definitions; an imported opaque model with distinct stone/brick material slots and a
  mirrored-UV area;
- a rotated 20 × 10 m field fixture, a part rotated 45° inside a non-uniformly scaled layer
  (constructed directly in headless fixtures because `EnvironmentLayer.validatePlacement` currently
  requires uniform layer scale through normal authoring), and a zero-depth/zero-width geometry fixture;
- malformed/missing/corrupt `paint/<hash>.splat` files, an out-of-directory hash/path attempt, a
  damaged project paint reference and an unresolved stored environment `PartPaints` entry whose part
  is no longer live (for damage/recovery tests).

Required automated coverage (headless unless a GPU device is required):

- `SplatMap`: layout from local XZ extents/physical scale/density (20 × 10 at 32/m → 640 × 320),
  rotation/translation independence and non-uniform scale rules, minimum 1 sample/axis and
  4096-longest cap with proportional density reduction, zero-width/depth refusal, nonnegative weights
  summing ≤ 255, channel order independence, exact replacement/erase byte math (50% → 128, then
  75.3%, 87.8%) computed fully in floating point before quantization, weak strokes and monotonicity
  (non-decreasing strength never reduces selected coverage), RGBA8 precision limits, semantic paint
  equality with reference fast path, hold/retrace non-compounding, segment-distance continuity
  across frame subdivisions and the full transformed local-XZ basis (including a rotated part
  inside a non-uniformly scaled layer), delta patch apply/undo/redo, payload hash/length validation
  and Reference/Paint round-trip.
- `Surface`/`ShaderLibrary`/`Project`: layered base/channel validation, 1–4 enabled layers, clearing
  last layer rejection, raw symbolic validation rejecting duplicate/unknown/fifth channel fields
  before typed conversion, unknown/invalid texture references and tile sizes, no window
  wrapping/actor eligibility, required programs include layered PBR/cel, format 10 encode/decode
  round-trip (painted/damaged/paint-less fields), texture use listing/rename/delete protection covers
  base and layers.
- `PaintTarget`/ownership: prop vs part targets, target keys, ambiguous-part refusal with an
  actionable diagnostic, hidden-target and brush-centre occluded-hit misses, local bounds/axis scales/transforms,
  union of enabled channels and per-slot texture listing, linked-layer reload/materialisation, part
  rename/delete/duplicate, layer reset, zone switch, duplicate independence, shared-layer edits
  preserving weights, profile of cross-slot proportional replacement.
- `PaintStore`/`Project`/scenarios: content-addressed blob write-before-manifest, atomic failure
  refusal, missing/wrong-size/wrong-hash/invalid-metadata damage retained with reason, startup
  acceptance with visible diagnostics, explicit Retry Load re-reading/validating the payload while
  preserving current history and unregistered work (no watchers), Reset Paint/Retry Load
  availability (healthy → Reset only, damaged → both, unpainted → neither) on targets and
  unresolved stored environment part entries without a live part, cancelled-stroke GPU texture
  restoration, external polling suspended during active strokes and resumed against the latest
  file (including multiple external edits during one stroke), external reload rejection preserving
  live state/history/file, registration failure injection on the second of several payload writes
  leaving unreferenced blobs while the previous manifest/referenced payloads/live state/history
  remain intact, scenario
  capture/fork/restore, registration undo/redo affecting only registered paint, paint undo/redo
  affecting only live paint, Reset Paint availability/undo/redo, duplicate copy, layer reload/zone
  round trip, and paint → register → repaint → undo → fork preserving staging identities without
  unnecessary restaging (semantic equality). Verify source model/project image checksums are
  untouched.
- Rendering: zero-coverage resolution to base technique for imported/project bases under PBR/cel
  and zero-coverage equivalence within a painted map; layered technique selection only with a painted
  map; damaged/unavailable → `StaticDiagnostic`; sampler count/layout (11 PBR, 7 cel) with four-slice
  `TextureType2DArray` layer arrays, preparation/resampling, one array-wide role-matrix format
  selection (albedo/emissive BC7 sRGB or RGBA8 sRGB; roughness/metallic BC7 linear or RGBA8 linear;
  mixed-format normal maps force shared RGBA8 linear; BC5 only when every contributor is eligible),
  base vs layer normal decoding mismatches in both directions keeping base decoding independent,
  source-set cache reuse across tile/lighting/name changes, transactional replacement rollback on
  edit/undo/external-reload failure, failed undo/redo preserving history stacks/accepted
  libraries/GPU bindings/persisted project, release ordering, 272-byte uniform packing, reusable
  binding array (no per-frame allocation), draw-group keys separate definitions/maps, dirty-region
  paint upload; layered cel ignores roughness/metallic and layered output is opaque; imported base
  normal mapping preserves the `static-material.glsl` tangent-frame convention (including mirrored
  UVs) while project layers use metric UVs; mirrored-UV imported-normal comparison before the first
  stroke, after painting a patch and after erasing everything.
- Editor/paint tool: channel union listing and proportional-replacement warning; target/preview ring;
  in-viewport radius shortcut; settings locked per stroke; active-stroke protection (undo/redo
  refused, registration refused on editor/MCP paths, external polling suspended until stroke end,
  stroke cancelled
  before delete/duplicate or any operation that could capture/replace/invalidate the target or its
  owning layer/settings such as `setLayerSettings`, layer/scenario reset or fork); miss or occluded/hidden hit clears
  interpolation anchor; releasing the mouse outside the target commits accumulated changes;
  escape/selection/mode-change cancel restores exact state and GPU texture with no history/writes;
  zero-strength/unchanged/miss no history; ambiguous-part refusal with diagnostic; first-stroke
  creation/undo/redo; mid-stroke changes apply next stroke; density editable before map/read-only
  after; Reset Paint from Inspector whenever paint exists and Retry Load only for damaged paint,
  including unlayered targets and unresolved stored environment part entries; damaged target cannot
  be painted; registration blocked until repaired/reset/retried.

## Editor acceptance (SC-001 – SC-008)

1. **SC-001** — On an imported opaque courtyard with stone/brick slots, create a layered shader with
   Imported base, assign Grass to Red (tile 2 m), select the first part, enter paint mode, paint a
   wide lawn and a narrow soft edge. Confirm grass appears by the next frame, unpainted gaps and the
   second courtyard match their original appearance, and both PBR/cel lighting show identical
   unpainted reference areas. Resize radius via `[`/`]`, erase a patch, cancel a stroke and undo/redo
   one completed stroke; confirm exact restoration and one undo per completed stroke. Drag a stroke
   past the part boundary and release outside; confirm the accumulated painted portion commits as
   one undo step. Compare mirrored-UV imported areas before the first stroke, after painting and
   after erasing everything.
2. **SC-002** — Create a project-texture base (Soil) and four layered channels (Grass/Gravel/Mud/
   Leaves with distinct tiles). Paint each channel and an overlap; verify all four plus base appear,
   Alpha controls only the fourth layer weight while output stays opaque. Paint 50% gravel over full
   grass in both channel orders and verify equal shares within one percentage point; full-strength
   stroke replaces prior coverage; undo restores the mix. Reuse the definition on two placements and
   change a layer texture/tile, verify both update with zero weight changes; remove/restore a channel
   and verify weights are dormant/reused with no intervening changes. Use layer normal maps that
   individually select BC5 and RGBA8 linear and confirm the whole normal array uses one format with
   matching appearance; verify a BC5 project base over RGBA8 layer normals and an RGBA8 base over
   BC5 layer normals each keep the base's own normal decoding and zero-coverage appearance; verify
   albedo/emissive arrays keep sRGB interpretation (BC7 sRGB or RGBA8 sRGB) while roughness/metallic
   stay linear. Edit a texture shared by two differently tiled definitions and confirm the shared
   array is reused without rebuilding identical pixels.
3. **SC-003** — On a 20 × 10 m field at default density confirm dimensions 640 × 320; rotate/translate
   before first paint and confirm the same dimensions. On horizontal targets at two densities, a
   non-uniformly scaled copy and a part rotated 45° inside a non-uniformly scaled layer, paint with
   a 1 m hard brush and measure a circular 2 m world diameter within one sample per edge on both
   axes. The non-uniformly scaled layer rotated-part case is verified by the headless fixture and
   matrix tests; interactive editor authoring currently restricts layer placement scale to uniform
   (`EnvironmentLayer.validatePlacement`), so its acceptance covers rotated parts in uniformly
   scaled layers and non-uniformly scaled targets.
4. **SC-004** — Drag a straight 5 m path at 30 and 60 displayed fps; confirm no gaps and matching
   coverage within one percentage point at corresponding samples, visible changes during the drag and
   one undo to reverse. Hold still/retrace a 50% stroke on a bare patch: stays 50%; two further
   separate strokes reach 75% and 87.5% within one percentage point. Retrace a 50% erase and confirm
   it halves once.
5. **SC-005** — Perform ten strokes, ten undos and ten redos; verify all four channels match the
   completed result exactly. Confirm a cancelled stroke, a miss and five idle frames add zero edits or
   writes; cancel after several visible draft frames and confirm both stored weights and the uploaded
   GPU texture match the pre-stroke state on the next frame. Erase every pixel and confirm the
   map/layout remain; use Reset Paint and confirm it is one undo step, permits a new density and
   returns to unpainted; undo restores the map/redo removes it. During an active stroke attempt
   undo/redo, delete/duplicate, scenario registration (editor and MCP), multiple external file edits,
   an MCP layer settings change and scenario fork/reset: undo/redo and registration are refused,
   external polling is suspended for the stroke and resumes against the latest file after cancel,
   and the stroke is cancelled before the mutating operation executes so no unrelated history
   command captures the draft and a later undo cannot restore cancelled paint.
6. **SC-006** — Register two painted scenarios; paint further local strokes without re-registering,
   undo/redo paint and shared definitions, switch zones, duplicate a prop/part, reload layers and
   reopen both scenarios. Every target retains expected coverage/extent; only the copy changes after
   duplication; undoing/redoing a re-registration swaps only the registered version while live paint
   remains; no source asset changes. Confirm a duplicated part's paint is independently editable and
   renamed/deleted/undo targets follow ownership. Paint an already registered target, undo that
   stroke and fork the scenario: pixel-identical paint preserves staging identities and does not
   restage or add history.
7. **SC-007** — Attempt invalid layered channels/definitions, a zero-width target, a damaged/missing
   paint payload, a rejected external manifest reload and a failed registration/payload write. Each
   must identify target/reason, leave the last valid saved scenario recoverable, avoid manifest
   writes and preserve history/live state on refusal (a failed multi-map registration may leave
   already-written content-addressed blobs unreferenced). For damaged paint confirm the target is visibly diagnostic, cannot be
   painted/registered, recovers by restoring the payload with Retry Load (preserving current history
   and unregistered work), or by Reset Paint (undo restores the damaged diagnostic while it remains
   damaged). Confirm Reset Paint is available for healthy and damaged paint while Retry Load is
   enabled only for damaged paint (both disabled when unpainted), including when the target's current
   shader is unlayered and for an unresolved stored `PartPaints` entry in the environment layer
   Inspector whose part is no longer live. Force a layer-array preparation failure during a shared
   texture edit (e.g. memory/dimension failure via a test seam) and confirm the edit rolls back,
   previous bindings remain renderable, and an actionable diagnostic is reported. Force the same
   preparation failure during undo/redo of a library edit and confirm both history stacks, accepted
   libraries, existing GPU bindings and the persisted project remain unchanged. Register a scenario
   with several new painted maps and inject a payload write failure on the second blob: registration
   is refused; any already written content-addressed blob may remain unreferenced, but the previous
   manifest, referenced payloads, live state and history are intact.
8. **SC-008 (Phase 3 portion — target isolation; also verifies spec Edge Cases for ambiguous targets, sampled-position occlusion and active strokes)** — On adjacent parts sharing a shader/layer, drag
   from the selected part across the seam onto its neighbour and back. The neighbour receives zero
   coverage changes and no new map; no line bridges the missed region on re-entry; one undo restores
   the selected part. Attempt to paint both members of an ambiguous part pair (identical name and
   submesh range) and confirm refusal with an actionable diagnostic. Place an opaque occluder
   between the camera and part of the selected field: a brush centred behind the occluder receives
   no paint and no line bridges the occluded cursor path, a hidden target cannot be painted through,
   and a visible-centre brush whose footprint extends beneath the occluder may paint the covered
   footprint area on the selected target (footprint occlusion is out of scope). Occlusion is sampled
   at cursor positions only: a fast stroke jumping across a thin occluder between two valid sampled
   hits may paint beneath it (accepted limitation).
   **SC-008 (Phase 4 portion — mixed slots)** — Within one part, paint across two differently
   shaded layered slots and verify one shared map and unchanged unlayered slots; verify a slot not
   using the selected channel warns about proportional replacement and matches the shared-weight
   result.

Record test output, screenshots, measured dimensions/diameters, coverage percentages, history/write
deltas, payload diagnostics and source asset checksums with the implementation review.
