# Validation guide

From the Sugoi root use .NET 10 and Python 3. Keep an isolated copy of the pre-migration cast (IQM plus `.morphs`/`.morphs.bin`) for comparison if one is available. No GPU capture or shader rebuild is required because the vertex layout, `shaders/mesh.vert` and GPU bindings do not change.

```sh
python3 -B -m unittest discover -s tools/tests -p 'test_*.py'
dotnet test test/Sugoi.Tests.fsproj -c Release
dotnet run --project Sugoi.fsproj -c Release
```

## Authoring conversion

Raw intermediate exporters remain unchanged: Blender writes a base IQM and scratch `morphs.json`/`morphs.bin`, and the glTF path writes a base IQM plus raw intermediates. Convert with the single shared step:

```sh
python3 tools/morphs_to_sugoi.py <path>/morphs.json <path>/base.iqm [--morphs NameA,NameB]
```

Verify:

- The output IQM contains a valid `SUGM` extension, and no `.morphs` or `.morphs.bin` output exists.
- Re-running against an already embedded IQM is rejected; an input with no usable controls leaves the base model unchanged.
- `--list-morphs` writes nothing and reports required/selected/skipped/remaining/excess counts. `--morphs`, `--automatic-only` and conflicting selections keep the existing rules.
- Conversion failures (stale v2 identity, duplicate/unknown selection, >128 usable controls, overlapping/out-of-range targets, non-finite deltas, missing/extra tracks, invalid weights, invalid binary coverage) identify the source and cause and leave the prior output unchanged.
- Running the conversion test fixtures exercises exact-zero omission, normal-only and subnormal retention, per-vertex offset counts/records and the `SUGM` read-back check. `tools/tests/blender_morphs.py` and `tools/tests/check_cast.py` expect embedded outputs; the Blender fixture needs Blender when available and is optional otherwise.

## Runtime loading and playback

`dotnet test` covers the device-free paths:

- `Iqm` extension walking skips unknown extension names, handles no extension and reports malformed extension nodes without reading outside the model.
- `ActorAsset` accepts a valid embedded payload and rejects: wrong magic/version, truncation, misaligned/overlapping sections, duplicate `SUGM` blocks, wrong vertex count, duplicate/blank names, >128 controls, invalid clip/sample counts, non-monotone offsets, out-of-range control indices, non-finite geometry values and sample weights outside `[0,1]`. Each failure names the asset and cause and other actors remain loadable.
- A manifest containing `Morphs` fails loudly; `Id`, `Name`, `Model`, `Portraits`, `Textures` and `Sway` load as before.
- `MorphPlayback` uses one flat sample array plus `ClipOffsets`; blend results for paused, fractional, looping, blended and missing-track cases match the existing reference values within `0.0001`. The 128-control overlap, independent instance, reset and warm-allocation tests remain green, including a 1,000-frame zero-morph-allocation pass, unweighted-control skip and zero duplicated deformation bytes for a second instance. A manual-only/zero-automatic payload has `samplesCount == 0`, every clip `sampleOffset == samplesOffset`, and an aligned `samplesOffset`.
- The geometry slice upload uses the file's byte offset/length and equals the stored `B`-word offset table plus `P` 8-word records; no raw-delta expansion, repack or per-clip sample copy occurs.

In the running game:

1. Load an embedded actor and confirm the Inspector lists the same automatic and manual control names in the same order; manual weights and crossfades work and automatic rows stay read-only.
2. Play seated and standing clips and compare the visible surface and outline with the pre-migration baseline; confirm a second instance stays independent.
3. Check a model with no morphs and a model with an unrelated foreign extension still spawn and animate normally.
4. Inspect a loaded actor via an IQM reader unaware of `SUGM` (or the existing `IqmTests` geometry/animation assertions): geometry, skeleton and clips remain readable.

## One-time migration of the current cast

The repository had sidecars for Akane and Shinji (manual v1) and Natsuki and Rei (animated v2). The temporary migration tool was run over `assets/actors` on 2026-12-24 with the pre-migration IQM, `.morphs`, `.morphs.bin` and manifest copies preserved at `/tmp/sugoi-109-baseline/actors/{Akane,Shinji,Natsuki,Rei}`. The tool and the legacy sidecar reading code have since been deleted per the feature plan; old sidecar packs must be regenerated from source exports.

For every actor the migration verified:

- The IQM carries one valid `SUGM` extension; the manifest no longer declares `Morphs`; `.morphs` and `.morphs.bin` no longer exist.
- `Id`, `Name`, `Model`, `Portraits`, `Textures` and `Sway` are unchanged in the manifest.
- Control names, ordering, automatic/manual classification, packed geometry and flat sample blocks are byte-for-byte equal to the payload rebuilt from the pre-migration IQM and sidecar pair; sampled weights therefore agree within `0.0001`.
- The base IQM bytes are unchanged apart from the extension bookkeeping fields.

Full file hashes, control lists, automatic/manual splits, sample statistics and comparison evidence are recorded in [migration-baseline.md](./migration-baseline.md). Interactive posed surface/outline inspection remains the visual confirmation step for the running game.

## Acceptance map

| Criterion | Check |
|---|---|
| SC-001 | Tool tests convert both v1/v2 sources to an embedded IQM with no sidecar; playback tests match control order and weights. |
| SC-002 | Embedded load tests open only the model, use the geometry slice upload, hold one flat sample block and skip all sidecar work. |
| SC-003 | Migration over Akane, Natsuki, Rei and Shinji matches recorded controls/weights/appearance and removes sidecars and manifest `Morphs` fields. |
| SC-004 | Malformed-payload, duplicate-block, legacy-field and corrupt migration cases each report asset/cause; unrelated actors still load. |
| SC-005 | 128-control overlap, instance independence, reset, zero duplicate upload, unweighted-control skip and a 1,000-frame warm-allocation zero-allocation pass succeed unchanged. |
| SC-006 | Header/size/offset assertions pass and an extension-unaware IQM reader loads geometry and animation unchanged. |

## Recorded validation results (2026-12-24)

Commands executed from the repository root:

```sh
python3 -B -m unittest discover -s tools/tests -p 'test_*.py'
DOTNET_ROLL_FORWARD=Major dotnet build Sugoi.fsproj -c Release --nologo
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj -c Release --nologo
```

Observed results:

- Python authoring tests: 25 tests passed, including converter CLI/atomic replacement, v1 binary coverage and base-table validation, staged IQM verification, `SUGM` pack/read-back, zero-control and empty-selection handling, and the embedded format contract.
- .NET build: succeeded with no warnings; test suite: 851 tests passed.
- Shipped cast: Akane and Shinji carry 8 manual controls each; Natsuki carries 57 controls (1 automatic); Rei carries 57 controls (19 automatic). Each has exactly one `SUGM` extension, no `.morphs`/`.morphs.bin` files and no manifest `Morphs` field.
- Migration comparison: every migrated payload is byte-for-byte equal to the payload rebuilt from its pre-migration IQM and sidecar pair; see [migration-baseline.md](./migration-baseline.md).
- Malformed embedded payloads (bad version/magic/length, duplicate `SUGM`, overlapping/header-overlapping sections, non-zero offset-table padding, wrong vertex/clip/sample/control counts, invalid names, misaligned/out-of-bounds sections, non-finite or out-of-range values) are rejected with asset id and cause while unrelated manifests still scan; a manifest declaring `Morphs` is reported and skipped without aborting the scan.
- Allocation/playback regressions remain green: 128-control overlap and reset, instance independence/shared upload, flat clip/frame/control indexing, and the 1,000-frame warm-playback zero-allocation check.

Open external checks (not available headlessly in this environment):

- Interactive rendering comparison of posed surfaces and outlines for the migrated cast in `dotnet run --project Sugoi.fsproj -c Release` (SC-001/SC-003 visual half).
- The optional Blender fixture run (`tools/tests/blender_morphs.py` under Blender 4.1+) and the `check_cast.py` reference comparison over a full Blender/glTF export root (the source fixtures and reference dataset are not part of this checkout). These scripts were updated to the embedded IQM format and syntax-checked, but were not executed against Blender here.
