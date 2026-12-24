# Research — Embedded morph data in IQM models

## D1 — Extension carrier

**Decision**: Store the morph library in the IQM v2 extension list as an extension named `SUGM` with payload version 1. Append a new `iqmextension` node at a 4-byte-aligned file offset, point `ofs_extensions` at it (or link it from the existing tail), update `num_extensions`, `ofs_extensions` and `filesize`, and place a 16-byte-aligned payload after the base IQM. Leave every existing IQM offset and byte untouched.

**Rationale**: IQM v2 is the model's container and already reserves `num_extensions`/`ofs_extensions`; readers that do not know `SUGM` can ignore it while still loading geometry and animation. Appending avoids rewriting vertex, joint, pose and animation offsets and lets the converter verify the result by independent read-back. The payload uses payload-relative offsets, fixed-width little-endian tables and 16-byte alignment for the two large blobs so the runtime can slice and upload without rebasing or shifting.

**Alternatives considered**: An EOF trailer (simpler, but non-standard and harder for other IQM tools to preserve); stuffing binary in the IQM comment section (semantically text, likely printed or dropped); a new wrapper container (breaks IQM compatibility and tooling); leaving the sidecar but making it binary (does not remove the second file or the drift problem).

## D2 — Runtime-only payload

**Decision**: Embed only the runtime library: control names and order, automatic count, the prepacked sparse deformation block, and the flat automatic clip weight block. Do not embed raw authoring deltas, target tables, hashes or geometry fingerprints. Raw deltas and targets stay in the authoring intermediates and are consumed only by conversion.

**Rationale**: The runtime never needs raw targets after packing; keeping them would duplicate data, grow the file and invite the same drift the sidecar had. The model is a build artifact written by one converter, so a geometry fingerprint adds validation work without a supported editing path. Standard IQM tools that rewrite a model drop unknown extensions, which yields a valid morphless model instead of corrupt morph data.

**Alternatives considered**: Preserve authoring targets for round-trip editing (rejected: large and unnecessary); store an IQM geometry hash and check at load (rejected: opposite of memory-read optimisation and no supported same-file geometry editing flow); store provenance strings (optional and not needed for runtime).

## D3 — Geometry and sample representation

**Decision**: Reuse the exact spec 107 sparse geometry layout: for `V` vertices, `B = 4 * ceil((V+1)/4)` u32 words of monotone entry offsets, followed by `P` 32-byte records (control index, three position float bits, three normal float bits, zero padding), records ascending by control per vertex, exact-zero pairs omitted, normal-only and subnormal changes retained. The automatic samples are one flat float32 block, clip-major and frame-major (`frame * AutomaticCount + control`), with a small clip table giving each clip's payload-relative sample offset and count. Clip names, frame ranges, rates and order remain in the IQM animation table.

**Rationale**: The shader and `packCombinedWeights` already consume this geometry layout, so no shader or binding changes are needed and the geometry bytes are uploaded exactly as stored. Flat samples let `MorphPlayback` hold one array plus clip offsets instead of an array of per-clip copied arrays; the existing blend loop only needs an offset add. Storing only sample offsets/counts avoids duplicating IQM clip metadata.

**Alternatives considered**: A dense vertex-by-control table (rejected by spec 107 for size); storing per-clip `float32[]` sample arrays (rejected: requires per-clip copies); duplicating clip names/frames/fps (rejected: drift risk); recomputing clip sample offsets only from IQM frame counts (workable, but an explicit clip table makes validation and malformed-input diagnostics clearer at negligible cost).

## D4 — Validation and failure policy

**Decision**: Validate in two places. Conversion validates source selection, target geometry, finite values, limits, clip/track consistency and existing v2 identities before writing. The runtime independently validates the embedded payload's magic, version, length, alignment, single-block rule, all table bounds, control count/name uniqueness, vertex count, clip coverage, geometry offset monotonicity/record bounds/control indices/finite values and finite sample weights in [0,1]. Failures raise with the asset id and cause; the existing scan isolates one failed actor. Unknown extension names are skipped; no extension or a zero-control payload means no morphs; duplicate Sugoi blocks fail.

**Rationale**: Conversion protects publication; load protects against malformed or tampered assets and keeps unrelated actors available. The validation is a bounds-checked linear read of the stored tables, not a repack, so it preserves the memory-read goal. Removing hashes is safe because the payload and model are one artifact; no same-file fingerprint is promised.

**Alternatives considered**: Trust conversion entirely and skip load validation (rejected: would allow out-of-range shader reads and violate fail-loudly); retain v2 cross-file hashes (meaningless in one file); validate by rebuilding expected geometry (would reintroduce the removed packer).

## D5 — One shared conversion step

**Decision**: Keep `tools/morphs_to_sugoi.py` as the single conversion command for both Blender and glTF paths. It reads `morphs.json`/`morphs.bin` and the base IQM, validates and packs, appends the extension, and atomically replaces the IQM (default output is the input IQM path; `-o/--out` is an alternative output path). Existing intermediate exporters may keep emitting raw `morphs.json`/`morphs.bin` as scratch; they are not deliverables. `--morphs`, `--automatic-only` and `--list-morphs` keep their selection/listing roles; sidecar output flags are removed. Packing/extension logic lives in the converter with unit tests, not in F# runtime code.

**Rationale**: One implementation of packing and validation serves every authoring path, directly producing the same bytes the runtime uploads and avoiding a second F#/Python packer. Replacing the base IQM atomically on success mirrors the current “last valid output preserved” guarantee. Keeping the script name avoids unnecessary path churn while its contract changes to `--out` = finished IQM.

**Alternatives considered**: Write the extension directly in each exporter (rejected: duplicates packing/validation and complicates glTF); keep a standalone sidecar mode alongside embedded output (rejected: violates the replace-not-retain decision); require a new script name (unnecessary churn; documentation and contract carry the new role).

## D6 — One-time migration and removal

**Decision**: Convert the current cast during this feature with a temporary `tools/migrate_morph_sidecars.py`: read each IQM and its existing `.morphs`/`.morphs.bin`, apply v1 structural checks or v2 identity/range/clip/sample checks equivalent to the removed F# resolver, reuse the converter's packer, atomically write the embedded IQM, remove `Morphs` from the actor manifest and delete both sidecar files on success. After the cast is verified, delete the migration script, its legacy-format tests and all legacy reading code. Old sidecar packs are unsupported afterwards and must be regenerated from source exports.

**Rationale**: The current IQM plus sidecar pair contains all controls, deformations and tracks, so no Blender/glTF source is needed. Making migration temporary matches the “replace, not maintain” decision and removes a permanent maintenance burden.

**Alternatives considered**: Keep a permanent offline reader (rejected: contradicts the user decision and adds permanent format support); require re-export from source (rejected: sources are not all present in the repository); leave sidecars in place after migration (rejected: violates the single-file result).

## D7 — Manifest and loader boundary

**Decision**: Remove `Morphs` from the actor manifest model. `Assets.readManifest` explicitly rejects a manifest that declares a `Morphs` field (validate the raw symbol/projected field instead of silently ignoring it), and keeps `Id`, `Name`, `Model`, `Portraits`, `Textures` and `Sway`. `Assets.loadActorAsset` reads embedded morphs from the same IQM bytes it decodes, validates before acquiring GPU resources, and uploads the geometry slice using a new `Gpu` offset/length path.

**Rationale**: Identity and paths remain asset-level; model-bound morphs follow the model. Rejecting a stale field makes a half-migrated manifest visible rather than silently morphless. Validating before GPU acquisition preserves the existing rollback/cleanup discipline.

**Alternatives considered**: Keep an optional `Morphs` field for fallback (rejected: permanently maintains the sidecar concept); ignore an unknown field (violates fail-loudly); move portraits/textures/sway into the extension (out of scope; they are asset configuration and used by discovery/editor tooling).

## D8 — Tests and evidence

**Decision**: Add Python tests for sparse packing parity, extension layout/alignment/read-back, atomic replacement, selection/capacity errors and absence of sidecar outputs; update Blender/glTF fixture tests to assert the embedded model. Add F# tests for extension walking, payload validation failure classes, flat sample indexing, missing/unknown/multiple extension behaviour, manifest `Morphs` rejection, slice upload size and existing allocation/capacity behaviour. Re-run the migration comparison against the four current cast actors and record the result in the validation guide.

**Rationale**: The shader and GPU binding contract do not change, so no shader rebuild or RenderDoc capture is required; device-free arithmetic and allocation tests continue to cover the deform path, while load/parse tests cover the new format boundaries.

**Alternatives considered**: Rely only on existing playback tests (rejected: does not prove the file layout or validation); keep sidecar-specific tests after deleting the format (rejected: dead tests); add GPU capture (unnecessary when inputs to the validated shader are unchanged, though existing capture evidence remains applicable).
