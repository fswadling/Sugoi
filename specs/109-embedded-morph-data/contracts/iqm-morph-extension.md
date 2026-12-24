# IQM morph extension contract

This is the on-disk interface between the shared authoring converter and the runtime. All integer and floating-point fields are little-endian. All offsets are **byte offsets relative to the payload start** unless explicitly described as file offsets. All lengths are bytes unless stated as word or float counts.

## IQM extension node

The IQM v2 header's `num_extensions` (byte 116) and `ofs_extensions` (byte 120) refer to a linked list of 16-byte nodes:

| Offset | Size | Field | Value |
|---|---|---|---|
| 0 | 4 | `name` | FourCC bytes `SUGM` (`53 55 47 4D`; little-endian u32 `0x4D475553`) |
| 4 | 4 | `num_data` | Payload byte length, equal to payload `byteLength` |
| 8 | 4 | `ofs_data` | Absolute file offset of the payload, 16-byte aligned |
| 12 | 4 | `ofs_extensions` | Absolute file offset of the next node, or `0` |

Conversion preserves every existing IQM byte and offset. It appends a node (linking from an existing tail when other extensions are present), updates `num_extensions`, points `ofs_extensions` at the first node when needed, and updates `filesize`. A base model already carrying `SUGM` is rejected rather than double-embedded. Readers skip extension names they do not know.

## Payload header (64 bytes)

| Offset | Size | Field | Rule |
|---|---|---|---|
| 0 | 4 | `magic` | Bytes `SUGM` (`0x4D475553`) |
| 4 | 4 | `version` | `1`; other versions fail loudly |
| 8 | 4 | `byteLength` | Total payload bytes including padding; `ofs_data + byteLength <= file length` |
| 12 | 4 | `vertexCount` | Must equal the IQM's `num_vertexes` and the decoded position count / 3 |
| 16 | 4 | `morphCount` | `0 <= morphCount <= 128` |
| 20 | 4 | `automaticCount` | `0 <= automaticCount <= morphCount` |
| 24 | 4 | `nameOffsetsOffset` | Offset of `morphCount` u32 name offsets; 4-aligned |
| 28 | 4 | `namesOffset` | Offset of the UTF-8 name blob; 4-aligned |
| 32 | 4 | `namesLength` | Name blob byte length |
| 36 | 4 | `clipCount` | Must equal the IQM animation count |
| 40 | 4 | `clipsOffset` | Offset of `clipCount` 8-byte clip records; 4-aligned |
| 44 | 4 | `geometryOffset` | Offset of the packed geometry block; 16-aligned |
| 48 | 4 | `geometryLength` | Geometry block byte length |
| 52 | 4 | `geometryEntryBase` | `B` in 32-bit words; must equal `4 * ceil((vertexCount + 1) / 4)` |
| 56 | 4 | `samplesOffset` | Offset of the sample block; 16-aligned |
| 60 | 4 | `samplesCount` | Number of float32 values in the sample block |

Header fields are fixed. A payload with `morphCount == 0` is valid and behaves as a morphless model; conversion omits the extension when no usable controls remain. All sections lie inside `[0, byteLength)`, do not overlap, and obey their alignment.

## Names

`nameOffsetsOffset` points to `morphCount` u32 payload-relative byte offsets. Each points to a NUL-terminated UTF-8 string inside `[namesOffset, namesOffset + namesLength)`. Names must decode as valid UTF-8, contain no embedded NUL, be non-empty after whitespace trimming, and be unique across the library. Index order is control order: `0 .. automaticCount - 1` are automatic controls and the remainder are manual controls. Names are the cue and Inspector contract; they are not duplicated anywhere else.

## Clip table

`clipsOffset` points to `clipCount` records of 8 bytes:

| Offset | Size | Field | Rule |
|---|---|---|---|
| 0 | 4 | `sampleOffset` | Payload-relative byte offset into the sample block; 4-aligned |
| 4 | 4 | `sampleCount` | Float32 count, equal to `automaticCount * IQM anim NumFrames` |

Records are in IQM animation order and carry no clip name, first frame, frame count or frame rate; those come from the IQM animation table. For clip 0 with a nonzero sample count, `sampleOffset == samplesOffset`. Each following clip starts where the previous one ended; the last ends at `samplesOffset + samplesCount * 4`. No gaps, overlaps or unclaimed samples are permitted. When `automaticCount == 0`, every `sampleCount` is zero, `samplesCount == 0`, every `sampleOffset` equals `samplesOffset`, and `samplesOffset` is 16-byte aligned and `<= byteLength` (the zero-length sample block starts at that aligned offset).

## Geometry block

The geometry block is exactly the sparse layout consumed by `shaders/mesh.vert` and produced by spec 107's packer:

- `B = 4 * ceil((vertexCount + 1) / 4)` u32 words of entry counts. Words `0 .. vertexCount` hold offsets `o[0..vertexCount]`; words `vertexCount+1 .. B-1` are zero padding.
- `P = o[vertexCount]` records, each 32 bytes (8 u32 words):
  - word 0: control index, in `[0, morphCount)`;
  - words 1..3: position delta x/y/z as IEEE-754 float32 bit patterns;
  - words 4..6: normal delta x/y/z as IEEE-754 float32 bit patterns;
  - word 7: reserved zero.
- Records are grouped by vertex: vertex `v` owns records `o[v] .. o[v+1] - 1`. Offsets are non-decreasing, `o[0] == 0`, and every vertex endpoint is `<= P`. Within a vertex records are ascending by control index.
- Exact-zero position+normal pairs are omitted; normal-only and any subnormal nonzero value are retained. All six float values in each record are finite.
- `geometryLength == 4 * B + 32 * P`. The packed bytes are uploaded to graphics memory unchanged; the shader receives `B` as `metadata.z`.

## Sample block

`samplesCount` IEEE-754 float32 values at `samplesOffset`, with no padding inside the block. For clip `i`, its `sampleCount_i = automaticCount * frameCount_i` values start at `sampleOffset_i` (bytes) and are frame-major, then control-major: value `(frame, control)` is at float index `sampleOffset_i / 4 + frame * automaticCount + control`. Every value is finite and in `[0, 1]`. The runtime flattens the whole block into one `float32[]` and records each clip's start index in `ClipOffsets`; it does not copy per-clip arrays.

## Failure and compatibility rules

- No `SUGM` node: ordinary morphless actor. Unknown extension names: skipped.
- More than one `SUGM` node: invalid asset.
- Unsupported `version`: invalid asset.
- Truncated payload, out-of-bounds/overlapping sections, misaligned required fields, wrong vertex/clip/sample counts, invalid UTF-8 or duplicate/blank names, non-monotone offsets, out-of-range control indices, non-finite geometry values, or weights outside `[0, 1]`: invalid asset; report the asset id and cause and keep other actors available.
- No geometry fingerprint and no cross-file hash are stored. Conversion writes geometry and morphs together; a tool that edits geometry while preserving the extension is unsupported and must regenerate the model. A model whose extension was dropped is a valid morphless model.
- There is no authoring target table or raw delta data in the payload; those remain converter inputs.
