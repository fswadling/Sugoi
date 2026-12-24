# Validation guide

From the Sugoi root use .NET 10, Python 3, Blender with the repository exporter, glslc and a target GPU. Keep an isolated build of 227d614 with its original shader for baseline runs.

```sh
python3 -B -m unittest discover -s tools/tests -p 'test_*.py'
blender --background --factory-startup --disable-autoexec --python-exit-code 1 --python tools/tests/blender_morphs.py
glslc shaders/mesh.vert -o /tmp/sugoi107.vert.spv
cmp /tmp/sugoi107.vert.spv shaders/mesh.vert.spv
dotnet test test/Sugoi.Tests.fsproj -c Release
dotnet run --project Sugoi.fsproj -c Release
```

Use the same compiler version for byte comparison. Exercise the SC-001 boundary set and independently malformed 129 inputs, confirming conversion rejects 129 usable selections while loading rejects 129 declared controls before filtering. Verify no partial publication and no failed asset affects another.

Export an artist-prepared copy with the existing Blender workflow in [106](../106-animated-morph-targets/quickstart.md). In a fresh trial directory set D to its absolute path with morphs.json, morphs.bin and Akane.iqm.

```sh
python3 tools/morphs_to_sugoi.py "$D/morphs.json" "$D/Akane.iqm" --list-morphs
python3 tools/morphs_to_sugoi.py "$D/morphs.json" "$D/Akane.iqm" -o "$D/akane.morphs"
```

Load a separate test asset root with matching manifests. Check 57 usable manual names plus one linked correction on a synthetic asset. Search mixed case, switch ownership, enable Active and pause where a correction reaches zero. Clear filters. Check a second instance stays neutral while the first uses all 128 influences. Compare captured surface and outline vertex outputs with independent posed results within 0.0001.

## Export regression checks

Run the Blender fixture above before conversion. Confirm the SC-001 required-group allowances before manual-key eligibility. Confirm 129 required groups fail with names and preserve previous files. With 128 required groups plus optional candidates, confirm listing still works and --automatic-only succeeds. Supply artist-prepared sources for Akane, Rei, Mari, Natsuki, Ren and Shiraishi; record any unavailable source with reason and leave SC-002 open until supplied. Exercise both SC-002 trials through conversion and loading, including explicit empty selections (129 selected yielding 128 controls). Verify named omissions, the exact tiny nonzero changes from SC-002 and normal-only deltas. Check malformed ranges on both versions and independently substitute the IQM and binary for v2. Never claim to detect a structurally indistinguishable v1 swap.

## Recorded evidence (T018, 2026-12-23)

Device-free verification ran the Python converter/Blender-fixture logic (30 tests, 1 fixture test skipped because `SUGOI_MORPH_FIXTURES` was unset) and the Release .NET suite (818 tests passed). Observed counts:

- Converter listings: 8, 9, 57 and 128 usable manual selections reported remaining allowances 120, 119, 71 and 0; 129 usable controls reported remaining -1 with excess 1; mixed selections with 1 required control and 4 or 3 manual controls reported remaining 123 and 124.
- Explicitly selecting 128 usable manual keys plus one empty manual key produced 128 controls and reported the omitted name; a normal-only subnormal change was retained.
- Live filter transitions covered mixed-case substring search, All/Manual/Automatic ownership and Active (positive effective weight). Hidden rows retain their edits and clearing filters restores the full list.
- Blender execution, interactive Inspector/UI checks, GPU capture and cast trials remain pending because this host has no Blender or GPU capture tool and only the Akane fixture is checked in.

## Historical SC reconciliation (T032/T037/T041)

Executed the available quickstart checks on 2026-12-23; unavailable external checks are recorded as open rather than signed off.

| Criterion | Status | Evidence / remaining gap |
|---|---|---|
| SC-001 | Open | Python converter and Release tests cover boundary conversion/loading/playback and 129 rejection; Blender fixture execution and interactive filter/legacy checks remain unavailable. |
| SC-002 | Open | Empty/normal-only/subnormal converter tests pass; six artist-prepared cast sources are not available (`cast.md` pending, only Akane checked in). |
| SC-003 | Partial | 128-control overlap CPU test matches independent sums, normals and outline extrusion within 0.0001; GPU capture on both passes (T024/T034/T038) remains pending. |
| SC-004 | Partial | Warm allocation test and packed Akane bytes below the 5,121,280-byte dense baseline pass; measured graphics allocation and second-instance upload evidence await T036/T040. |
| SC-005 | Open | Benchmark matrix awaits named hardware, driver, settings and at least 1,000 measured frames per cell (T028/T029/T040). |

Production assets remain untouched (`assets/` has no changes). Blender, RenderDoc/GPU target, the five missing cast sources and benchmark hardware are not available on this host.

## GPU capture

Use two clips named ActivePose and NeutralPose with identical skeletal transforms at every frame. Give the single automatic control a constant weight of 1 in ActivePose and 0 in NeutralPose. Use the same library and fixed sample time throughout. Only one clip contributes per instance.

1. Use RenderDoc on the Vulkan backend or an equivalent post-vertex capture tool. Load the deterministic T023 fixture with a fixed camera, nonzero outline width and frozen pose. Play ActivePose with all 127 manual weights positive. Keep the second instance on NeutralPose with no manual weights throughout. Record the tool version, build, fixture identity, transforms, pose, clip time and expected control order.
2. Capture a frame in preview and one in gameplay. For the reset capture, clear the first instance’s manual weights and switch it directly to NeutralPose with no fade. Evaluate one pose update. Verify identical bone matrices and all 128 weights zero. Do not edit the automatic weight directly. Identify both draws per instance by mesh, model matrix and outline width (zero for cel, positive for outline). Save event IDs, the vertex weight uniform and post-vertex outputs for indexed vertices, including the later mesh. Map draw-local rows to combined indices using the index buffer and base vertex.
3. Check metadata.z against the padded offset table length in words on both passes (cel and outline), including after reset. Compare all 128 weight lanes with the expected weights. Use the independent T023 source deltas and pose to calculate world positions and normals and homogeneous clip coordinates before perspective division. Compare vWorldPos, vWorldNormal and gl_Position by component. For the outline only, add the normalized transformed smooth normal times the recorded width before projection. Both draws expose the same unextruded vWorldPos. Use the same pose for neutral and reset references with their own model transforms.
4. Record maximum absolute errors per pass and instance, worst vertex and capture locations. Require finite values and error ≤ 0.0001 for every component. Missing outputs or unavailable hardware leave T024 pending. Screenshots and CPU-only comparisons cannot satisfy this check.

## Performance measurements

For each cast member reconcile source names with selected, grouped and skipped names. Record trial paths and identities. For the original eight-key Akane on both builds, then full and 128 overlapping libraries on the new build, run one and six copies, idle and active, both passes (cel and outline) on. Fix hardware, driver, release settings, resolution, camera, pose sequence and sync mode. Warm up, then collect at least 1,000 frames per cell. Report median and p95 frame milliseconds, shared and instance graphics bytes, upload count and warm allocation deltas. Keep capture overhead out of timing. Mark unavailable measurements pending.

## Updated acceptance, 2026-12-24

- SC-001 Blender boundary tests now pass, including rejection of 129 keys with owner names. Interactive Inspector checks remain pending.
- SC-002 passed the six [cast trials](cast.md) and Blender library fixtures, including empty, normal-only and tiny keys.
- SC-003 passed the [post-vertex comparison](benchmarks.md#gpu-capture-record-t024) in preview and gameplay simulation, including reset and a neutral second actor.
- SC-004 and SC-005 have all 16 timing cells and [Vulkan memory and upload traces](benchmarks.md#vulkan-allocation-and-upload-measurements-t029). Bound deformation storage decreased by 85.25% on eight-key Akane. The enclosing allocation pool remained 16 MiB.
