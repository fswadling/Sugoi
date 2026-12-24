# Data model

## Terms

- **Embedded morph library** — The morph data carried by one IQM: ordered controls, automatic count, packed deformations and per-clip automatic tracks. It replaces the `.morphs` manifest and `.morphs.bin` data pair.
- **Legacy morph companion** — The pre-existing `.morphs` + `.morphs.bin` pair, read only by the temporary one-time migration and deleted with the migration tool once the current cast is converted.
- **Actor manifest** — S-syntax configuration for identity and asset paths: `Id`, `Name`, `Model`, `Portraits`, `Textures`, `Sway`. It declares no `Morphs` field.

## IQM extension carrier

The model's header extension fields (`num_extensions` at byte 116, `ofs_extensions` at byte 120) point to a linked list of 16-byte `iqmextension` nodes:

| Field | Meaning |
|---|---|
| `name` | FourCC bytes `SUGM` (little-endian u32 `0x4D475553`) identifying the Sugoi morph payload. |
| `num_data` | Payload length in bytes. |
| `ofs_data` | Absolute file offset to the payload, 16-byte aligned. |
| `ofs_extensions` | Absolute file offset of the next node, or 0. |

Other extensions may coexist and are skipped. A base IQM with no Sugoi node loads as a morphless actor. A second `SUGM` node is an error. Conversion appends a node to the list (linking from an existing tail when present) and updates `num_extensions`, `ofs_extensions` and `filesize`; all base IQM bytes and offsets remain unchanged.

## Embedded payload

All integers are little-endian. All offsets are relative to the payload start unless stated otherwise. The payload is version 1; `byteLength` includes any padding needed to keep tables and blobs aligned. The complete layout and field rules are in [the IQM extension contract](contracts/iqm-morph-extension.md).

| Section | Contents |
|---|---|
| Header (64 bytes) | `magic` (`SUGM`), `version`, `byteLength`, `vertexCount`, `morphCount`, `automaticCount`, `nameOffsetsOffset`, `namesOffset`, `namesLength`, `clipCount`, `clipsOffset`, `geometryOffset`, `geometryLength`, `geometryEntryBase`, `samplesOffset`, `samplesCount`. |
| Name offsets | `morphCount` u32 payload-relative byte offsets into the name blob. Index order is the control index; indices `0 .. automaticCount-1` are automatic, the rest manual. |
| Name blob | `namesLength` bytes of NUL-terminated UTF-8 names. |
| Clip table | `clipCount` records of `{ sampleOffset : u32 bytes, sampleCount : u32 floats }`, one per IQM animation in IQM order. |
| Geometry | `V+1` monotone u32 entry counts (padded to `B = 4 * ceil((V+1)/4)` words) followed by `P` 32-byte records: control index, three position float bits, three normal float bits, reserved zero word. |
| Samples | `samplesCount` float32 automatic weights, clip-major and frame-major (`frame * automaticCount + control`). |

`P` is the last offset table entry. Exact-zero position+normal pairs are omitted by conversion; normal-only and subnormal changes are retained. Records within a vertex are ascending by control. `geometryEntryBase` is `B` in 32-bit words, the value the shader's `metadata.z` needs.

## Runtime entities

- **`Iqm.Extension`** — A bounds-checked extension node view returned by the IQM extension walk: name FourCC, absolute data offset and byte length. `Iqm.Model` is unchanged; the walk is a separate read over the same bytes.
- **`ActorAsset.EmbeddedMorphs`** (parse result, before GPU acquisition) — `Names`, `Count`, `AutomaticCount`, `Playback` (optional), `EntryBase`, and the geometry slice `(offset, length)` into the IQM bytes.
- **`ActorAsset.ActorMorphs`** (shared loaded asset) — unchanged shape: `Names : string array`, `Count`, `Playback : Actor.MorphPlayback option`, `EntryBase : uint32`, `Buffer : Gpu.Buffer`. `AutomaticCount` is derived from `Playback`. One instance holds one uploaded deformation buffer; instances share it.
- **`Actor.MorphPlayback`** — flat representation: `{ AutomaticCount : int; Samples : float32 array; ClipOffsets : int array }`. `ClipOffsets.[i]` is the starting float index for IQM clip `i`; clip `i` length is `AutomaticCount * model.Anims.[i].NumFrames`. Indexing is `ClipOffsets.[i] + frame * AutomaticCount + control`. A manual-only library has `Playback = None`.
- **Packed geometry block** — The exact bytes the vertex stage reads. Its format is unchanged from spec 107; only its location moves into the IQM.
- **Automatic weight track** — One clip's frame-aligned weights for automatic controls, stored inside the flat sample block; clip identity, frame count and rate come from the IQM animation table.

## Validation rules

Conversion validates the raw authoring source using the existing selection, capacity, geometry, finite-value, clip/track and v2 identity rules before writing; it then verifies the embedded payload by independent read-back and replaces the model atomically. Runtime validation covers:

- one `SUGM` block at most; unknown extension names skipped; no block means morphless;
- magic, version, length, payload offset and 16-byte section alignment; all table offsets/lengths within the payload;
- `morphCount <= 128`, `0 <= automaticCount <= morphCount`, `vertexCount` equals the IQM vertex count;
- `clipCount == model.Anims.Length`; clip `i` has `sampleCount == automaticCount * Anims.[i].NumFrames`; sample records cover the sample block in order with no gaps or overlaps; when `automaticCount == 0`, every `sampleCount` is zero, `samplesCount == 0`, every `sampleOffset` equals `samplesOffset`, and `samplesOffset` is 16-byte aligned and `<= byteLength`;
- names are non-empty after whitespace trimming, unique, valid UTF-8 and NUL-terminated inside the name blob;
- `geometryEntryBase == 4 * ceil((vertexCount+1)/4)`; `geometryLength == 4 * B + 32 * P`; offsets start at 0, are monotone and end at `P`; every record has a control index in `[0, morphCount)` and finite position/normal float values;
- all sample weights are finite and in `[0, 1]`;
- an embedded library with zero controls is valid and equivalent to no morphs; conversion omits the extension when no usable controls remain.

On failure the actor is reported with asset and cause and skipped; other actors load. A manifest declaring `Morphs` fails loudly. There is no geometry fingerprint and no cross-file hash.

## Lifecycle

1. **Authoring** — Blender or glTF tooling writes a base IQM plus scratch raw `morphs.json`/`morphs.bin` intermediates.
2. **Conversion** — The shared converter validates the source, builds the payload, appends it to the base IQM and atomically replaces the output IQM. No `.morphs` or `.morphs.bin` deliverables are produced.
3. **Load** — `Iqm.decode` parses the model as before; the extension walk locates `SUGM`; the payload parser validates and returns names, entry base, geometry slice and flat playback; the geometry slice uploads to one shared GPU buffer and the actor asset is built.
4. **Playback** — Instances sample `MorphPlayback.Samples` at `ClipOffsets.[anim] + frame * AutomaticCount + control`; manual weights and ownership behave exactly as before.
5. **Migration** — The temporary migration tool converts the current IQM + legacy sidecar pairs, removes `Morphs` from the manifests and deletes the sidecars. It is then deleted with the legacy reader and tests; old sidecars are no longer a supported input.
