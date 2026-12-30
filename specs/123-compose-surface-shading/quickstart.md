# Validation guide · Spec 123

Run from the Sugoi root. These checks target the completed implementation. Use a disposable checkout for destructive fixture tests. Requires the .NET SDK targeting net10.0, restored project dependencies, glslc and the usual Sugoi native libraries. The editor needs SDL3, working graphics and a display.

## Establish the reference before implementation

Run the build and test commands below on 18d41ff first. Record existing failures separately. Save reference frames of Midori School at identical resolution, camera, lighting, actor pose and animation time for the comparisons below. Record the multiset of scenario, zone, layer, part name, start, count and inside vector for all four old Panes blocks (196 entries). Use a separate reference checkout so old and new manifests never cross-load.

## Compile and run

After implementing the [shader contract](contracts/rendering.md), rebuild all affected outputs. A missing entry point or failed compile blocks validation.

```bash
set -e
export DOTNET_ROLL_FORWARD=Major
for shader in static.vert window.vert static.frag static-cel.frag window.frag window-cel.frag cel.frag
do
  glslc -Ishaders "shaders/$shader" -o "shaders/$shader.spv"
done
dotnet build Sugoi.fsproj
dotnet test test/Sugoi.Tests.fsproj --nologo
dotnet run --project Sugoi.fsproj --no-build
```

For the baseline skip the shader loop. Choose Play for the editor. Backtick toggles play mode. Check startup diagnostics and copied shader files. On exit check for invalid resource or release errors.

## Headless evidence required

- Project and scenario tests compare the converted example to the captured multiset. Reject older versions, duplicate keys, invalid directions and unsupported expressions. Verify two current-format round trips including inactive layers and explicit overrides identical to parent values.
- Resolver and history tests cover mixed alpha modes, a slot repeated on two primitives, default −1, a missing slot, conflicting assignments, linked reload, editable rename, duplication, undo and generation reuse. Check no mutation of shared assets.
- Batch tests include a culled object becoming visible, opposite inside vectors sharing one compatible group, mirrored facing, A/B/A transparent runs, camera reversal and a moving door. Verify pose changes and camera movement do not rerun authoring resolution. Run the warmed 600-frame allocation assertion and unchanged-view no-upload check.
- Check shared shader entry points and sampler counts against [rendering](contracts/rendering.md). Confirm one source each for body cel lighting and fade. Headless tests cannot establish visual parity.

## Editor and visual checks

1. **SC-001.** Compare baseline and current views. Include textured metal, matte objects, emissive material, cutouts and mirrored geometry. Measure exterior distances perpendicular to the nearest pane point. At 6, 6.5 and 7 m expect authored opacity, halfway to one and one. Inside and on the plane expect authored opacity. Check both finish cases. Turn an animated actor across the light, then use a vertical sun. Inspect face stability, hair, eye masks, outline and expressions.
2. **SC-002/005.** Place two copies of one desk and two of one window. Choose PBR and cel on each pair. Verify static cel follows actor body bands without face treatment. Reverse the camera across overlapping glass with an actor between. Confirm correct occlusion and independently directed fades, including full opacity. Toggle a layer off, stream out and return.
3. **SC-003/006.** Follow [the Inspector contract](contracts/authoring.md) for Whole and one blend slot. Expand, wrap, flip, unwrap and clear. Undo and redo each action. Check a sibling and frame remain unchanged where appropriate. Save and reopen twice. With the app closed change only lighting in the saved manifest, reopen and verify the tree. Attempt a second fade and confirm a local explanation and no history entry.
4. In a disposable copy remove a referenced target, save and restore the target. Check one contextual diagnostic and automatic recovery. Separately try an unknown modifier and check the assignment location and reason. Never save over the reference project during negative tests.

Record screenshots, test results, allocation counts and any discrepancies against SC-001–006 before convergence.
