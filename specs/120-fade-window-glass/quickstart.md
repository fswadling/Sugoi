# Quickstart: Distance-based window glass

**Feature**: `120-fade-window-glass` · **Date**: 2026-12-28

This is the validation/run guide for the feature. Implementation details and exact test names live
in [plan.md](./plan.md), [data-model.md](./data-model.md) and [contracts/](./contracts/).

## Prerequisites

- .NET 10 SDK (`net10.0`) and the existing repository native libraries (see repository README).
- `glslc` for rebuilding the two static shaders.
- Run all commands from the repository root (`/home/fswadling/Repos/Sugoi`).

## Build and shader compilation

```bash
glslc -fshader-stage=vert shaders/static.vert -o shaders/static.vert.spv
glslc -fshader-stage=frag shaders/static.frag -o shaders/static.frag.spv
dotnet build
```

The `.fsproj` `CopyShaders` target copies the updated `.spv` files to the output directory; no
project-file change is needed. Existing source modules compile unchanged in order (no new source
file).

## Automated headless validation

```bash
dotnet test test/Sugoi.Tests.fsproj
```

Optional focused run while developing (filter by test class/name):

```bash
dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~EnvironmentLayerTests|FullyQualifiedName~EnvironmentBatchTests|FullyQualifiedName~SelectionTests|FullyQualifiedName~ProjectTests|FullyQualifiedName~ScenarioForkTests|FullyQualifiedName~ZoneTests"
```

Expected headless coverage:

- **Fade math (SC-002, FR-002–FR-005)** in `EnvironmentLayerTests`:
  - at 0.1 m intervals outside from 6 m to 7 m, ten successive increases from 18% to 100% opacity;
    return path matches within 1 percentage point;
  - from inside (side >= 0) opacity stays at near appearance at every distance;
  - smoothstep zero slope at both boundaries, monotonic in between, fastest near middle;
  - rotated/translated oriented bounds and the wide-pane side-approach case (closest point, not
    centre);
  - validation rejects zero/non-finite inside directions, invalid ranges and duplicate keys;
  - `proposeInsideDirection` selects the thin local axis oriented toward layer bounds and flips
    correctly.
- **Batch/render data (FR-001, FR-007)** in `EnvironmentBatchTests`:
  - a selected part's `Blend` submesh receives enabled pane bounds/inside parameters; its opaque
    frame/mask submeshes and unselected panes receive disabled parameters;
  - selection change marks the batch dirty and rewrites staging; deselection clears enabled values;
  - camera motion keeps fade parameters unchanged and causes no fade-driven uploads; clean
    fixed-camera frames gather/upload nothing; transparent reorder preserves `Fade` parameters;
  - warmed-up camera motion allocates nothing over 600 frames (use existing
    `TestSupport.assertAllocatesNothing` pattern).
- **Authoring/persistence (FR-001, FR-008, SC-006)** in `SelectionTests`, `ZoneTests`,
  `ProjectTests`, `ScenarioForkTests`, `GameplayStateTests`:
  - enable/flip/disable each record one `LayerSettingsSet`; undo/redo restores settings; no-op
    records nothing; linked layers are accepted;
  - save/reopen, scenario capture/fork/restage, reset-to-source and layer removal/undo preserve
    selections and inside directions; unresolved entries remain stored and are reported;
  - project DTO omits empty `Panes`, round-trips non-empty entries, decodes missing field as empty,
    rejects invalid directions; v3 projects remain loadable.

## Manual validation in Midori School

Open the repository `project.manifest` scenario (Midori School) in editor/play. Use the editor
camera or player camera as the active camera (both drive the fade).

### Outside approach and retreat (Story 1, SC-001–SC-003)

1. Walk down the corridor toward a selected classroom window. At 7 m or farther (outside the
   room), the pane appears as a softly tinted, fully opaque glass surface; repeatedly
   furnishing/unfurnishing the room (10 changes) — no contents are visible through the glass.
2. Continue to 6 m: the view clears smoothly and monotonically; at 6 m or closer the pane shows
   its authored near tint at 18% opacity with classroom details visible as before.
3. Reverse/retreat mid-band: the same distances produce the same opacities; stop at 6 m and 7 m
   and oscillate across either boundary — no flicker or abrupt switch.
4. Teleport/jump the camera while outside: the destination distance applies immediately.

### Inside is always transparent (Story 2, SC-002)

1. Enter the classroom (or place the editor camera inside its bounds) and look at its selected
   windows from 1 m and from 8 m across the room: opacity stays at the authored near appearance
   (18% tint) at both distances; never opaque.
2. Hold the character still and move the camera to matching distances on both sides of a pane:
   outside follows the distance fade; inside stays near appearance. Changing the room layer's
   loading/manual state at a fixed camera pose leaves opacity unchanged when the layer is visible.
3. Pass two adjacent panes outside at different distances: each reveals independently; turning in
   place leaves opacities unchanged.
4. Step across the inside/outside boundary while farther than 7 m: the rule switches in one frame
   (no temporal blend) as recorded in the spec.

### Mixed surfaces and collisions (Story 3, SC-004)

1. Compare a selected room window, a glazed sliding door, a cabinet, pool water, decorative/service
   glass and an unselected/exterior window at 1 m and 8 m from outside: only room-bounding selected
   window/door glass fades; all others keep their existing appearance.
2. Walk through an open doorway: it stays clear at every distance. Move a sliding pane: the effect
   moves with the glass. Walk through the opening and collide with the closed pane: collision
   results are unchanged.
3. Repeat the same route and confirm room loading/unloading points are unchanged.

### Editing and persistence (FR-008, SC-006)

1. Select an eligible window part in the Outliner/Viewport; Inspector shows **Window fade**. Enable
   it: the pane opts in with a proposed inside direction. Use **Flip inside** and verify the effect
   switches sides (outside fade on the opposite side; inside clear).
2. Undo/redo the toggle and flip; each is one step and restores the previous state.
3. Save and reopen the project; capture/fork/restage the scenario; make the layer editable and
   reset it to source; remove/undo the layer: selections and inside directions survive. If a
   selected part no longer resolves after a source edit/reset, a diagnostic names the layer/source/
   pane and the entry remains stored.
4. Select a part with no blended glass submesh: the section is unavailable/refused with a
   diagnostic.

### Performance check (FR-007, SC-005)

- Fixed camera with unchanged scene: frame statistics show no fade-driven rebuilds/uploads; clean
  frames allocate nothing (headless assertions).
- Slow camera passes along the classroom frontage: no added stutter; existing transparent
  reordering behaves as before.

### Shader parity checklist

- `static.vert` and `static.frag` compile cleanly and their `.spv` files are rebuilt.
- Visual results match the pure `paneFadeFactor` expectations (6 m near, 7 m opaque, inside near,
  smoothstep); if a discrepancy appears, fix the GLSL and CPU reference together.
