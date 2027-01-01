# Validation guide — Simplify shader programs

[Plan](plan.md) · [Spec](spec.md) · [Data model](data-model.md) ·
[Authoring contract](contracts/authoring.md) · [Rendering contract](contracts/rendering.md)

## Build, shader check and tests

```bash
set -e
export DOTNET_ROLL_FORWARD=Major
tmpdir=$(mktemp -d)
trap 'rm -rf "$tmpdir"' EXIT
for shader in static.vert static.frag texture.vert texture-pbr.frag layered.vert layered-pbr.frag \
              window.vert window.frag grass.vert grass-pbr.frag mesh.vert cel.frag outline.frag; do
  glslc -O -Ishaders "shaders/$shader" -o "$tmpdir/$shader.spv"
  cmp "$tmpdir/$shader.spv" "shaders/$shader.spv"
done
for removed in static-cel.frag layered-cel.frag texture-cel.frag window-cel.frag grass-cel.frag; do
  test ! -f "shaders/$removed"
  test ! -f "shaders/$removed.spv"
done
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
dotnet run --project Sugoi.fsproj --no-build
```

Expected:

- Every surviving shader binary matches its source after recompilation; the five cel shader
  sources and binaries are gone.
- `SurfaceTests` passes: the four programs validate; the fixed `GroundChannels` record needs no
  presence checks, while `Blend` textures reject a resource on `Unused`/`Independent`, duplicate or
  blank active names and an unknown texture; painted bindings reject an `Unused` channel; technique
  mapping yields only the retained techniques.
- `EnvironmentLayerTests` passes: technique selection covers imported opaque/masked/blend material
  (alpha mode independent of the `Blend` channel role), project-texture base (opaque only), a
  constant roughness/metallic binding selecting the layered path with the zero-coverage binding,
  a plain ground staying PBR whatever is painted on its maps, layered paint, grass, window
  override including the invalid-bounds fade suppression, a damaged consumed map diagnosing while
  a damaged dormant map renders normally, and each diagnostic path.
- `ShaderLibraryTests` passes: static/actor resolution rejects the opposite family; Standard ↔
  Grass conversion preserves ground/channels/bindings and discards only grass settings; program
  edits keep the program; rename/duplicate/delete behave as before. The `requiredPrograms` tests
  are gone with the function.
- `ProjectTests` passes: format 14 round-trips all four programs; all 21 grass scalar fields
  round-trip as tagged bindings, and raw numbers, invalid endpoint forms or invalid paired
  gradients are refused without changing accepted state; format 13 (and older) is refused
  with `expected 14`; unknown program tag, wrong-program field, wrong-family reference,
  missing/duplicate channel key and out-of-range values fail naming the definition/assignment.
- `SelectionTests` / `ShaderPanelTests` pass: edits and conversions are one undo step, equal values
  add no history or write, rejected edits leave library/history/paint unchanged; native frames
  over the per-program editors expose no lighting, face-lighting or outline controls.
- `GrassTests` / `GrassIntegrationTests` pass: all 21 scalar controls enumerate with their existing
  ranges, `OriginalMaterial` is absent on grass, and root evaluation matches the CPU mirror;
  feasible-coverage ordering accepts coordinated gradients and rejects independent-extreme
  violations even on disabled grass; shading validation without band fields; format 14
  round-trip; grass colour contrast controls and painted grass bindings retain endpoints and identify their source map; a binding to an undeclared map, an absent extra lane or an `Unused` channel is refused, and an unpainted source map evaluates to its zero endpoint.
- `GrassBatchTests` / `EnvironmentBatchTests` pass: the 624-byte vertex and 64-byte fragment
  grass pushes, every descriptor offset, the matching flat shader inputs, the paint flag for a
  lighting-only source, painted slope eligibility and the 24-layer input case.
- `SplatMapTests` / `PaintRolesTests` / `PaintPersistenceTests` / `TexturePanelTests` / `McpTests`
  pass: map identity, source and sparse paint-set rules; channel
  definitions drive roles/labels/consumers; an `Unused` channel declares no role, so a shared map
  with `Blend` on one slot and `Unused` on another is valid and dormant roles survive unchanged;
  dormant paint and budget rules unchanged; no definition edit or conversion rewrites paint samples.
- Diagnostic regressions pass after the cel pipelines are removed: a missing static shader and a
  damaged **consumed** paint map render the diagnostic through PBR, a damaged dormant map renders
  normally, a missing actor shader keeps the skinned diagnostic appearance, and the diagnostic
  sampler count matches the PBR pipeline.
- The bundled `project.manifest` opens at format 14 with `Standard` → Standard, `SchoolGlass` →
  Window, `Grass` → Grass, `ActorStandard` → AnimeActor, and the scene renders as before.

## Shared fixture setup

Unless a scenario says otherwise: the converted bundled `project.manifest` (Midori School, one
`Standard`, one `Window` "SchoolGlass", one `Grass`, one `AnimeActor` "ActorStandard" as default)
with matched camera, light, wind time and grass quality (`High`) against the pre-change captures.
Use the Spec 129 reference machine and PBR benchmark route for SC-006.

**Pre-change captures (do this before applying the change)**: record matched views of the school
scene — lawn (with path paint and wind), windows from inside and outside, opaque window frames, and
the actor's face/outline from two light angles — for SC-004.

## Acceptance walkthrough

Legend: run the step once in the editor and once in gameplay/playback where a scene view is
involved. Record pass/fail evidence per criterion.

### SC-001 — four programs in one library

1. Create one definition of each program (Standard, Window, Grass, AnimeActor) from the Shaders
   panel; confirm the create picker offers exactly those four and the editor shows only that
   program's controls (no lighting selector, no modifier stack, no face-lighting or outline
   switch).
2. On an environment part, a prop, a material slot and an actor, inspect the assignment pickers:
   static targets list Standard/Window/Grass only; actor assignment and the project actor default
   list AnimeActor only.
3. Save, close, reopen: all four definitions load and show the same controls.
4. Confirm saved `AnimeActor` text contains no face-lighting or outline field.
5. (Headless evidence) `SurfaceTests`/`ShaderLibraryTests` assert that an actor reference cannot be
   used where a static reference is required and vice versa.

### SC-002 — painting the ground and grass together

1. Start with two placements sharing a Standard definition over imported ground (fixture lawn).
2. Convert to Grass. Define the four primary channels: Blue = `Blend` with a path texture, Red and Green = `Independent`
   ("Lawn density", "Blade height"), Alpha = `Independent` for roughness. To use the bundled set instead, take the existing `Grass` definition, which
   is `Red Independent "Lawn density"`, `Green Independent "Blade height"`, `Blue Blend "Blue"`
   with the "Worn earth" texture, `Alpha Unused`, and `Roughness = Constant 1`. When using the
   bundled definition, first change Alpha to `Independent` (for example "Roughness") so step 3
   can bind roughness to it.
3. Bind density to Red, height to Green and roughness to Alpha. Then rebind density to Primary.Blue (250 → 0) for the path test. Paint the first placement only; check at 0 %, 50 % and 100 % coverage that each mapped value
   equals its endpoints/interpolation within one paint step, that the second placement's samples
   are unchanged, and that the shared Blue channel drives path coverage and grass density together
   (250 → 0 blades/m²).
4. Repeat with a project-texture base.
5. Disable, re-enable and remove grass: paint samples of every placement are unchanged.
6. On a fresh target set one slot's Alpha to `Unused` beside a slot that declares `Blend` on Alpha on the same
   target: no role conflict is reported and the retained map role is unchanged.

### SC-003 — conversions, undo, history

1. On the bundled `Grass` definition: Remove grass → Standard (grass settings discarded, ground,
   channels, bindings and paint kept). Undo restores the exact previous definition; redo removes
   again.
2. On `Standard`: Add grass → Grass with default grass settings; disable and re-enable it and
   confirm every grass value returns unchanged.
3. Confirm Window and AnimeActor offer no conversion action, and Standard/Grass offer only each
   other.
4. Each completed conversion adds exactly one history entry regardless of how many placements use
   the definition.
5. Save and reload between steps; reopen restores the values.

### SC-004 — the school scene is unchanged

1. Open the converted project; compare against the pre-change captures at the matched views:
   ground and path appearance, lawn coverage and wind, window fading from both sides, opaque
   window frames, actor face lighting and silhouette.
2. Confirm no manual reassignment, repaint or material retuning was needed.
3. Confirm ordinary transparent imported materials still render blended (not opaque) and masked
   materials still alpha-test, now that the static cel pipelines are gone.
4. Bring up the diagnostic presentation for a missing static shader, a missing actor shader and a
   damaged paint map that the draw consumes: static diagnostics now draw through the PBR path,
   actor diagnostics keep the skinned path, and all three stay conspicuous. Damage a dormant map
   and confirm the surface still renders normally and the map stays recoverable.
5. Check the saved definitions: `Standard` uses Standard, `SchoolGlass` uses Window, `Grass` uses
   Grass, `ActorStandard` uses AnimeActor; the actor default, assignments and paint resolve by
   their existing names.

### SC-005 — invalid input and refusals

1. Using a copy of the manifest, feed in turn: an unknown program tag; a `Window` carrying a
   `Grass` block; a static assignment naming `ActorStandard`; an actor assignment naming `Grass`;
   a channel definition with a texture on `Independent`; a duplicated or missing channel key in
   `Channels`; a missing texture resource; a conflicting channel role on a shared target; a
   format 13 file.
2. Every case is refused naming the definition/assignment and the cause, with accepted project,
   history and file unchanged; valid edits remain undoable afterwards.
3. In the editor, attempt to assign an actor definition to a static target and vice versa: the
   picker does not offer it, and a submitted wrong-family edit is refused.

### SC-006 — performance

1. Run the PBR benchmark fixture (`state/Benchmark.fs`, High, 1920 × 1080, 60 s traversal on the
   reference machine) and confirm ≥ 95 % of frames complete within 1/60 s.

### SC-007 — program surface review

1. Review the four programs and their controls in editor and manifest: each has one set of
   permitted settings; no definition can contain another program or choose a lighting/outline
   variant.
2. Create each program and edit Standard, Window and Grass in a running project: no build or
   restart is needed. For AnimeActor, verify creation, assignment and the read-only note.

### SC-008 — several maps on one target

1. Use two placements of one Standard definition. Fill all four primary channels with texture
   layers. Add Vegetation and Detail. Check that only independent or unused channels are offered.
   Bind roughness to Detail.Red (0.2 → 0.8). Before painting, verify 0.2 and no new blobs.
2. Paint Detail.Red before painting Primary. Convert to Grass and bind height (0.1 → 0.8 m)
   and width to Vegetation.Red. Set three other independent controls on Vegetation.GBA.
   With Primary.Red at 50%, set Vegetation.Red to 100% and Detail.Red to 0%. Expect 0.8 m
   and 0.2 roughness. Reverse the extra values and expect 0.1 m and 0.8. At 50% expect
   0.45 m and 0.5 within one paint step. Check surface colour tracks the primary blend only.
3. Paint all Vegetation channels to full. Compare map hashes before and after stroke, erase,
   reset, undo and redo. Each action touches only the selected map on placement one. Check
   one history step per stroke, cancellation on selection change and matching preview/playback.
4. Rename, reorder, duplicate the definition and reassign the copy. Verify stable IDs and samples.
   Block removal while bound. Unbind, remove and undo: check the dormant samples return.
   Remove it again without undoing, recreate the same name, and verify the new map has a fresh
   ID and zero samples. Repeat conversion, save/reload, registration and stream out/in.
   Duplicate a placement and verify subsequent strokes remain isolated.
5. Exercise shared slots with equal IDs and different IDs bearing equal names. Reject malformed
   sources, duplicate IDs, extra Blend and mismatched layouts with accepted state intact. Damage
   a distinct extra blob on a copy, recover it and verify other map hashes remain intact.
6. Repeat on a project-textured base. Record baseline and multi-map frame times and resident paint layers on the SC-006 route with the `state/Benchmark.fs` multi-map fixture (an informational measurement measured against the same route; SC-006 remains the only performance gate). Check unused maps add no samples.

### SC-009 — painted grass appearance and lighting

1. In headless tests enumerate the 21 fields in data-model §3. Exercise each as a constant,
   then painted with increasing and decreasing endpoints. An untouched source and coverage byte 0
   both give the zero endpoint, byte 128 gives the interpolation at 128/255, and byte 255 gives
   the full endpoint. Check the existing ranges and absence of OriginalMaterial on grass.
   Reject malformed and non-finite values, even on disabled effects. Round-trip both modes.
2. Accept sparse shade 0.4 → 0.9 and dense shade 0.2 → 0.7 on the same source. Reject the
   same pair on independent channels (sparse 0.4, dense 0.7 is reachable). Accept sparse
   0.9 → 0.5 and dense 0.3 → 0.7 on two primary Blend channels because both cannot be full.
   Reject equality at either shared endpoint. Check diagnostics, last accepted state and history.
3. On two lawns sharing Grass, add Lighting. Map Red to transmission 0.2 → 1.6 and clump
   brightness 0.75 → 1.15, Green to both root shades from step 2’s shared case. At half
   strength expect approximately 0.9 transmission and 0.95 brightness within one paint step.
   Compare isolated controls first, then the combined effect. Check roots, ground, geometry
   and the other lawn remain unchanged. Bind tip lightening to the SC-002 path alongside
   density and check one undo restores all three effects. Verify reset, cancel, undo/redo,
   disable, conversion undo and reopen preserve the intended settings and samples.
4. Compare matching editor and playback views with a low backlight, then rotate the light.
   Freeze wind for the comparison, then resume it. Track fixed roots through gusts. Their
   painted inputs stay fixed while normals and illumination respond. Verify old constant
   defaults against SC-004. On an upward 45° surface, paint maximum slope from 30° to 60°.
   At zero it excludes blades and at full it admits eligible candidates. Test the existing
   tolerance at the constant and painted threshold too.
5. Check 624/64-byte uniform sizes, every descriptor offset and matching flat shader inputs.
   Use tiny valid maps for the full 24-layer case (21 distinct grass sources, two material
   sources and Primary). Check a lighting-only source, missing samples, shared-slice reuse
   and invalidation after undo. Measure the painted lighting fixture on the SC-008 route,
   recording frame times, layer count and resident paint texture memory separately from the
   SC-006 baseline (for 24 layers: 6 MiB at 256², 24 MiB at 512², 96 MiB at 1024²). Confirm
   unused declarations and definition duplication allocate no resident layers; after a cancelled
   preview's resources retire, residency returns to its pre-preview level with no growth across
   repeated previews; a disabled grass effect allocates no grass-only layers; a damaged grass-only map
   leaves the ground rendering normally while grass is disabled.

## Result record

Recorded 2027-01-01. Automated checks verified without a GPU:

- Shader comparison: all 13 surviving shader binaries match their sources after recompilation
  (`static.vert`, `static.frag`, `texture.vert`, `texture-pbr.frag`, `layered.vert`,
  `layered-pbr.frag`, `window.vert`, `window.frag`, `grass.vert`, `grass-pbr.frag`, `mesh.vert`,
  `cel.frag`, `outline.frag`), and the five cel sources and binaries (`static-cel.frag`,
  `layered-cel.frag`, `texture-cel.frag`, `window-cel.frag`, `grass-cel.frag` and their `.spv`) are
  absent.
- `dotnet test test/Sugoi.Tests.fsproj --no-build` on the current build: 1681 passed, 0 failed,
  0 skipped (includes extra-only footprint, map-layout inheritance including damaged references,
  24-layer working set, paint-array residency across unused declarations, duplicates, disabled grass
  and repeated preview/cancel cycles, the combined SC-008 multi-map two-placement acceptance, grass
  eligibility/appearance paint-slice mask packing, primary-reset
  paint array identity, content-invalidated paint arrays, primary-less zero-layer protection,
  resident-array retention across pixel-only and multi-definition strokes, stored-map recovery
  selection while the target is hidden including a lone extra map, first-time stroke array
  preflight/rollback, transactional preflight and benchmark-fixture regressions).
- Bundled `project.manifest` open/verify: it is `Version 14`; the `ProjectTests` bundled Midori
  School manifest test loads it at startup decode and its `SchoolGlass` fade table matches
  `test/fixtures/midori-fades.txt`; its definitions are `Standard` → `Standard`, `SchoolGlass` →
  `Window`, `Grass` → `Grass` (Red/Green expressed as `Independent` channels, Blue `Blend` with the
  "Worn earth" texture, Alpha `Unused`, painted `Primary` bindings, `Roughness Constant 1`), and
  `ActorStandard` → `AnimeActor` (the default actor shader).
- GPU capture, benchmark and visual measurements remain pending (human at a GPU).

| Criterion | Where | Result | Notes |
| --- | --- | --- | --- |
| SC-001 | Editor + tests | Automated tests pass; walkthrough pending | `SurfaceTests`, `ShaderLibraryTests`, `EnvironmentLayerTests` and `ShaderPanelTests` pass; create/inspect/save steps need a human at a GPU |
| SC-002 | Editor + tests | Automated tests pass; walkthrough pending | `SelectionTests`, `GrassIntegrationTests`, `PaintRolesTests`, `PaintPersistenceTests` and `TexturePanelTests` pass; painting steps need a human at a GPU |
| SC-003 | Editor + tests | Automated tests pass; walkthrough pending | conversion/undo/history asserted in `SelectionTests` and `GrassIntegrationTests`; editor confirmation pending |
| SC-004 | Editor + playback | Pending (human at a GPU) | requires the pre-change captures and matched-view comparison |
| SC-005 | Tests + copy of manifest | Automated refusals pass; manifest copy pending | format/refusal cases covered by `ProjectTests`, `ShaderLibraryTests` and `McpTests`; editor picker checks pending |
| SC-006 | Reference machine | Pending (human at a GPU) | PBR benchmark route on the reference machine |
| SC-007 | Editor + manifest | Automated tests pass; review pending | program surface covered by `SurfaceTests`/`ProjectTests`; live edit without restart needs a human at a GPU |
| SC-008 | Tests + editor + playback + reference machine | Automated tests pass; remaining steps pending | multi-map rules covered by `SplatMapTests`, `PaintStoreTests`, `PaintTargetTests`, `PaintToolTests`, `GrassBatchTests` and `EnvironmentBatchTests`; frame-time/layer measurements pending |
| SC-009 | Tests + shader checks + editor + playback | Tests and shader checks pass; playback/GPU measurements pending | 21 bindings, ordering, packed sources, 624/64-byte uniforms and shader comparison verified headlessly; painted appearance and memory observations pending |
