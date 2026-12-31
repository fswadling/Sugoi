# Validation guide — reusable texture library and texture surfaces

[Plan](plan.md) · [Spec](spec.md) · [Authoring](contracts/authoring.md) ·
[Rendering](contracts/rendering.md) · [Image lifecycle](contracts/image-lifecycle.md)

Use after implementation in a disposable checkout from the Sugoi root. Install the .NET 10 SDK,
native Sugoi prerequisites, `glslc` and an SDL3 GPU-capable desktop. Capture baseline screenshots
of imported PBR, cel, SchoolGlass window fades and actor shading at fixed lighting before changing
the renderer.

## Build and run

```bash
set -e
export DOTNET_ROLL_FORWARD=Major
./native/build.sh                     # libcimgui.so + libtexcodec.so
tmpdir=$(mktemp -d)
trap 'rm -rf "$tmpdir"' EXIT
for shader in texture.vert texture-pbr.frag texture-cel.frag; do
  glslc -Ishaders "shaders/$shader" -o "$tmpdir/$shader.spv"
  cmp "$tmpdir/$shader.spv" "shaders/$shader.spv"
done
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
dotnet run --project Sugoi.fsproj --no-build
```

Expect no shader compilation, binary comparison or resource-binding errors. The bundled format 9
manifest opens with existing definitions, the default actor shader and scenarios intact. Confirm all
three checked-in shader binaries match the fresh temporary builds and were copied to the output
directory, and that the Textures panel appears in the editor dock and `Ctrl+Tab` panel cycle.

## Fixtures and automated checks

Create a disposable project with images under `assets/textures/` (unit-test fixture images may live
under `test/fixtures/textures/`):

- an asymmetric numbered checker with transparent areas (for orientation, alpha-ignored opacity and
  non-square images);
- a second distinct replacement image;
- a directional tangent-space normal map (including a mirrored copy test);
- two separate red-channel gradients for roughness and metallic, plus an entirely black roughness map;
- an emissive marker pattern;
- an unreadable/corrupt file and a file placed outside `assets/textures/` (for rejection tests).

Match the paths in the [manifest example](contracts/authoring.md), e.g.
`textures/ground/grass.png` and `textures/ground/grass-n.png`. Include a 10 m square mesh without UVs,
a mirrored copy, a shared material slot across submeshes, and a mixed opaque/cutout/blended fixture.
Record model and image checksums.

Required automated coverage:

- `TextureLibrary`/`Project` format 9: Prime round-trip for the example, empty library, omitted
  `Textures`, omitted optional fields, quoted paths with spaces, duplicates, invalid names/paths,
  out-of-directory paths, invalid tile sizes, unsupported nesting and old versions.
- `Surface`/`ShaderLibrary`: texture technique mapping, required programs include unused definitions,
  unknown resource rejection, validation of tile sizes and expression nesting.
- `ShaderUses`/registration: unknown refs, actor/window/cutout/blend rejection, effective inheritor
  rule, slot clearing exposes inherited texture, registration rejects unresolved/upload-failed uses
  with location, editor and MCP paths agree.
- Resolver/batch: resource identity in draw-group keys, tile metres in instance data, ineligible
  geometry diagnostic, two resources on one mesh stay distinct, same resource/two tile sizes share a
  group, next-frame publication after a resource image edit.
- Startup store (headless with stand-in GPU bindings where needed): recursive discovery restricted to
  `assets/textures`, one file read per image with fingerprint and decode applied to the same byte
  array (byte-based decode helper), no second file read on selection/zone switch, role preparation
  from retained pixels (albedo/emissive Display, normal Normal, roughness/metallic Numeric red),
  shared key reuse, per-role diagnostics, missing-map independent repair, balanced acquisitions/
  releases and shutdown cleanup.
- Upload failure injection at every fallible GPU stage (texture handle allocation, sampler creation,
  staging transfer-buffer creation, transfer-buffer map, command-buffer acquisition, copy-pass
  creation, command submission) proving: startup diagnostic isolation, editor edit rejection with
  previous state/history preserved and partial allocations cleaned up, and external candidate
  rejection. Also verify existing loader accounting/report remains unchanged.
- External manifest policy: local persist runs before poll (same-interval local edit wins the race),
  rejected external bytes are preserved and passive retries blocked, and a later deliberate local
  edit may overwrite the rejected external file.
- Panel: assigned map paths and per-role status are shown without image previews; no thumbnail or image-preview handle path exists; handles released on teardown.
- Shader binaries match freshly compiled GLSL sources; `git diff --check` clean.
- Verify rendering contracts: signed UV determinant for mirrored normals, no double sRGB decode,
  BC5 Z reconstruction, cel ignores roughness/metallic, defaults (normal/0.8/0/black), and an
  entirely black roughness map clamps to `0.05` without producing NaN/Inf in PBR lighting.

## Editor acceptance (SC-001 – SC-012)

1. **SC-001, SC-007** — In Textures create `Meadow` from the checker. In Shaders create `Ground`,
   choose Texture, `Meadow`, PBR. Assign `Ground` only to Midori School's Lawn. Verify the next
   displayed frame shows a repeating pattern, neighbours keep their appearance and source model/image
   checksums are unchanged. Drag repeat size, cancel, then repeat and release (one undo step). Undo
   and redo once each. Register, close and reopen; the pattern survives. Confirm an unregistered local
   assignment stays out of saved scenarios until registration.
2. **SC-002, SC-008** — On a 10 m edge count ten tiles at one metre and five at two metres. Double X
   scale only: X repeats double, Z stays unchanged. On Midori's non-uniformly scaled Lawn confirm a
   one-metre checker tile measures one metre per side and follows translation/rotation. Verify the
   mirrored copy and shared-slot seams. Add all five maps, check alignment/opaque output, clear each
   optional map independently and see defaults (normal, 0.8, 0, black); restore and reopen.
3. **SC-003, SC-004, SC-009** — Duplicate `Ground` and switch to cel. Put two copies of one mesh on
   the two definitions and keep an unrelated placement. Replace `Meadow`'s base colour with the
   second image: exactly the two dependent placements update, preserving each lighting/repeat size.
   Change one definition's tile size: only its users update. At fixed light verify cel ignores
   roughness/metallic edits; vary normal and emissive under angled light and darkness; round-trip
   PBR→cel→PBR and confirm all five map selections restore. Assign different resources to the same
   slot on two copies; verify through hide/show, unload/reload and zone switches.
4. **SC-005, SC-011** — Leave two definitions on `Meadow`, one unused. From each, Open in Textures;
   verify panel focus, selected resource, five path/status rows, both referencing definitions and
   unchanged scene selection. Rename (both references follow in one undo step), undo/redo. Attempt
   delete (refused, lists blockers); remove references then delete and confirm image files remain.
   After each action observe four idle frames with zero extra history entries or manifest writes.
   Switch zones/layers and confirm no image-file reads or GPU uploads occur after open.
5. **SC-006** — Reject an actor assignment, a window-fade+texture combination and a mixed
   opaque/transparent scope (unless a child override excludes the transparent material). Try an
   unreadable replacement, an out-of-directory path and a malformed external manifest; verify scene,
   history and external bytes survive. Close, move a used map aside, reopen: references remain, the
   Textures panel identifies resource/role/path, affected surfaces show the diagnostic appearance,
   unrelated content works and registration reports the location. Repair by choosing another
   readable project image (one missing map at a time is allowed) or restoring the file and reopening;
   all affected uses recover. Test malformed startup separately and confirm the file is untouched.
6. **SC-010** — Share one image path across two resources/roles. After project open, modify, add and
   remove files under `assets/textures/` while running: running textures and appearances
   remain those loaded at startup. Reopen to observe changes. Confirm the chooser lists only images
   under `assets/textures/` and never actor/environment/prop/sky images.
7. **SC-012** — Simulate GPU upload failure during startup (stand-in/limited test path) and verify the
   affected resource shows diagnostic appearance, reports resource/role/path, and unrelated resources
   remain usable. Simulate upload failure during an editor map change and an external manifest reload:
   previous resource, binding, appearance and history survive. Confirm a later valid change succeeds.

Record test output, screenshots, tile counts, frame of publication, diagnostic messages and
history/write deltas with the implementation review.
