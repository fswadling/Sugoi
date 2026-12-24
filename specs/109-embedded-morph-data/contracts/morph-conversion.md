# Morph conversion contract

## Shared converter

`tools/morphs_to_sugoi.py` is the single conversion step shared by the Blender and glTF authoring paths. It reads raw authoring intermediates and a base IQM, validates and packs the library, and writes the finished IQM with the `SUGM` extension defined in [iqm-morph-extension.md](iqm-morph-extension.md).

```sh
python3 tools/morphs_to_sugoi.py <morphs.json> <base.iqm> [options]
```

- `morphs_json` — raw intermediate document (`version` 1 manual or `version` 2 animated) written by the exporter/extractor; its referenced binary is resolved relative to the JSON document.
- `iqm` — base IQM v2 model without a `SUGM` extension. It is decoded only for table/identity checks and packed into the output unchanged apart from the appended extension and updated header fields.
- `-o/--out <path>` — output IQM. Default: the input `iqm` path, replaced atomically on success.
- `--morphs a,b,...` — ordered manual selection (existing meaning); `--automatic-only` excludes all manual controls; they conflict. Required automatic controls are never selectable.
- `--list-morphs` — print the discovered controls and counts and exit without writing anything.
- `--force` — allow overwriting an existing `-o` path that differs from the input path. The default in-place replacement is always staged and atomic.
- `--bin-out` and `.morphs`/`.morphs.bin` output modes are removed. No sidecar deliverables are produced; `morphs.json`/`morphs.bin` may remain as exporter scratch files.

### Conversion rules

1. Read and validate the source document and binary exactly as the existing converter does: source version and field types, selection and duplicate/unknown names, automatic grouping/identity and agreement within 0.0001, 128-control capacity after exact-empty filtering, finite deltas, target mesh ranges and non-overlap, binary coverage with no gaps, clip table agreement, sample counts and weights in `[0, 1]`. Version 2 also requires matching `iqm_sha256` and `data_sha256` against the actual inputs. Failures report the source context and cause and leave the last valid output untouched.
2. Build the sparse geometry block from the selected controls (automatic first, then selected manual) using the exact spec 107 packing rules: per-vertex offset counts, padded `B`, ascending control records, zero-pair omission, normal-only and subnormal retention.
3. Build the name table, clip table and flat sample block. Clip records follow IQM animation order; sample counts equal `automaticCount * NumFrames`; v2 track values are representative-weighted and validated for agreement.
4. Append one `SUGM` extension node and payload to the base IQM, preserving all other bytes and offsets, updating `num_extensions`, `ofs_extensions` and `filesize` and respecting 4-byte node/table and 16-byte payload/geometry/sample alignment. Reject an input that already carries `SUGM`.
5. Stage the output in the destination directory, verify it by independently parsing the written IQM and comparing its extension/library against the source (or equivalent structural checks), then `os.replace` into the output path. On any error, remove staging and leave the previous output untouched.

Exit status is `0` on success (including listings) and `1` with a diagnostic on failure. A selection yielding zero usable controls writes the base IQM unchanged (no `SUGM` extension) and reports zero controls. Conversion never emits a morph sidecar.

## Exporter boundary

- `tools/iqm_export_with_morphs.py` and `tools/extract_gltf_morphs.py` continue to emit the base IQM and raw `morphs.json`/`morphs.bin` intermediates in the existing source formats. Those are scratch authoring data; the finished model is produced by the shared converter.
- `tools/gltf_to_iqm.py` continues to write the base IQM without extensions; the glTF morph extraction and conversion steps follow it as before.
- Documentation and help text describe the converter as writing the finished IQM; no command directs users to install `.morphs`/`.morphs.bin` or set a manifest `Morphs` field.

## One-time sidecar migration (temporary)

During this feature only, `tools/migrate_morph_sidecars.py` converts existing assets from their IQM + `.morphs` + `.morphs.bin` pairs; it is deleted with the legacy reader once the current cast is converted.

```sh
python3 tools/migrate_morph_sidecars.py <actors-root>
```

- Discover actor manifests under the root; for each manifest with `Morphs`, read the IQM and sidecar pair.
- Version 1 sidecars receive structural/range validation; version 2 sidecars additionally verify recorded `IqmSha256`/`DataSha256`, vertex/clip identities and sample coverage equivalent to the removed runtime resolver. Reject malformed, corrupt or mismatched inputs without touching the model, manifest or sidecars.
- Reuse the converter's packing and extension writer to build the embedded output; stage and verify it atomically.
- On success, atomically replace the IQM, remove the manifest's `Morphs` field while preserving `Id`, `Name`, `Model`, `Portraits`, `Textures` and `Sway`, and delete both sidecar files. Report each converted or skipped actor; a failed actor leaves all its files intact.
- After the cast is verified, remove the script, its legacy-format tests and all legacy reading code. Old sidecar packs are unsupported afterwards; older assets must be regenerated from source exports.

## Actor manifest contract

A valid actor manifest has `Id`, `Name`, `Model`, `Portraits`, `Textures` and `Sway` as before, with **no** `Morphs` field. `Id`, `Name` and `Model` retain their existing defaults and path rules. A manifest that declares `Morphs` fails loudly at load; it is never silently ignored.
