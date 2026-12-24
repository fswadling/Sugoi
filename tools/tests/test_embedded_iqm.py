"""Contract tests for the Sugoi IQM morph extension (spec 109)."""

import struct
import sys
import tempfile
import unittest
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import morphs_to_sugoi as m

IQM_MAGIC = b"INTERQUAKEMODEL\x00"
EXT_FOURCC = b"SUGM"
PAYLOAD_MAGIC = b"SUGM"
PAYLOAD_VERSION = 1
HEADER = struct.Struct("<4s15I")


def make_iqm(mesh_names=("Body",), clip_frames=2, clip_names=("Idle",)):
    text = bytearray(b"\0")
    offsets = {}

    def add_text(value):
        if value not in offsets:
            offsets[value] = len(text)
            text.extend(value.encode() + b"\0")
        return offsets[value]

    mesh_blob = bytearray()
    first_vertex = 0
    for name in mesh_names:
        mesh_blob.extend(struct.pack("<6I", add_text(name), add_text(""), first_vertex, 1, 0, 0))
        first_vertex += 1
    anim_blob = bytearray()
    first_frame = 0
    for name in clip_names:
        anim_blob.extend(struct.pack("<3IfI", add_text(name), first_frame, clip_frames, 24.0, 0))
        first_frame += clip_frames
    ofs_text = 124
    padded = bytes(text) + b"\0" * ((-len(text)) % 4)
    ofs_meshes = ofs_text + len(padded)
    ofs_anims = ofs_meshes + len(mesh_blob)
    filesize = ofs_anims + len(anim_blob)
    header = struct.pack(
        "<16s27I", b"INTERQUAKEMODEL\0", 2, filesize, 0,
        len(text), ofs_text, len(mesh_names), ofs_meshes, 0, first_vertex, 0,
        0, 0, 0, 0, 0, 0, 0, len(clip_names), ofs_anims,
        first_frame, 0, 0, 0, 0, 0, 0, 0)
    return header + padded + bytes(mesh_blob) + bytes(anim_blob)


def read_iqm_anim_frame_counts(raw):
    count, start = struct.unpack_from("<II", raw, 84)
    return [struct.unpack_from("<3IfI", raw, start + i * 20)[2] for i in range(count)]


def parse_embedded(raw):
    """Independent read-back parser for the SUGM extension contract."""
    assert len(raw) >= 124 and raw[:16] == IQM_MAGIC
    assert struct.unpack_from("<I", raw, 16)[0] == 2
    filesize = struct.unpack_from("<I", raw, 20)[0]
    assert filesize == len(raw)
    num_ext, ofs_ext = struct.unpack_from("<II", raw, 116)
    node = ofs_ext
    seen = set()
    payloads = []
    for _ in range(num_ext):
        assert node and node + 16 <= len(raw)
        assert node not in seen
        seen.add(node)
        name = raw[node : node + 4]
        num_data, ofs_data, next_ofs = struct.unpack_from("<III", raw, node + 4)
        assert ofs_data % 16 == 0 and ofs_data + num_data <= len(raw)
        if name == EXT_FOURCC:
            payloads.append((ofs_data, num_data))
        node = next_ofs
    assert node == 0
    assert len(payloads) == 1, payloads
    offset, length = payloads[0]
    payload = raw[offset : offset + length]
    (magic, version, byte_length, vertex_count, morph_count, automatic_count,
     name_offsets_offset, names_offset, names_length, clip_count, clips_offset,
     geometry_offset, geometry_length, entry_base, samples_offset, samples_count) = \
        HEADER.unpack_from(payload, 0)
    assert magic == PAYLOAD_MAGIC and version == PAYLOAD_VERSION
    assert byte_length == length
    assert align_up(vertex_count + 1, 4) == entry_base
    assert geometry_length >= entry_base * 4 and (geometry_length - entry_base * 4) % 32 == 0
    sections = [
        (name_offsets_offset, morph_count * 4, 4, "name offsets"),
        (names_offset, names_length, 4, "names"),
        (clips_offset, clip_count * 8, 4, "clips"),
        (geometry_offset, geometry_length, 16, "geometry"),
        (samples_offset, samples_count * 4, 16, "samples"),
    ]
    occupied = []
    for start, count, alignment, label in sections:
        assert start >= 64 and count >= 0 and start + count <= length, label
        assert start % alignment == 0, label
        if count:
            occupied.append((start, start + count, label))
    occupied.sort()
    end = 0
    for start, limit, label in occupied:
        assert start >= end, (label, end)
        end = limit

    names = []
    seen_names = set()
    for i in range(morph_count):
        local = struct.unpack_from("<I", payload, name_offsets_offset + i * 4)[0]
        assert names_offset <= local < names_offset + names_length
        end = payload.index(b"\0", local)
        name = payload[local:end].decode("utf-8")
        assert name.strip() and name not in seen_names
        seen_names.add(name)
        names.append(name)

    clips = [struct.unpack_from("<II", payload, clips_offset + i * 8) for i in range(clip_count)]
    offsets = [struct.unpack_from("<I", payload, geometry_offset + v * 4)[0] for v in range(vertex_count + 1)]
    assert offsets[0] == 0 and offsets[-1] * 32 + base_words_byte(entry_base) == geometry_length
    for v in range(vertex_count + 1, entry_base):
        assert struct.unpack_from("<I", payload, geometry_offset + v * 4)[0] == 0, v
    records = []
    for v in range(vertex_count):
        assert offsets[v] <= offsets[v + 1]
        for i in range(offsets[v], offsets[v + 1]):
            control, p0, p1, p2, n0, n1, n2, zero = struct.unpack_from(
                "<I6fI", payload, geometry_offset + entry_base * 4 + i * 32)
            assert control < morph_count and zero == 0
            assert all(x == x and abs(x) != float("inf") for x in (p0, p1, p2, n0, n1, n2))
            records.append((v, control, (p0, p1, p2), (n0, n1, n2)))
    samples = struct.unpack_from("<%df" % samples_count, payload, samples_offset) if samples_count else ()
    assert all(0.0 <= x <= 1.0 for x in samples)
    return {
        "payload": payload,
        "vertex_count": vertex_count,
        "names": names,
        "automatic_count": automatic_count,
        "clips": clips,
        "offsets": offsets,
        "geometry_offset": geometry_offset,
        "records": records,
        "samples": samples,
        "samples_offset": samples_offset,
        "samples_count": samples_count,
    }


def align_up(value, alignment):
    return (value + alignment - 1) // alignment * alignment


def base_words_byte(entry_base):
    return entry_base * 4


class EmbeddedFormatTests(unittest.TestCase):
    def make_result(self, names=("Auto", "Manual"), automatic=1, vertex_count=2, samples_per_clip=(0.25, 0.5)):
        raw = make_iqm(mesh_names=("Body",), clip_frames=len(samples_per_clip), clip_names=("Idle",))
        clip_frames = [len(samples_per_clip)]
        return {
            "vertex_count": vertex_count,
            "names": list(names),
            "automatic_count": automatic,
            "geometry": struct.pack("<II", 0, 0) if vertex_count == 2 else b"",
            "entry_base": m.align_up(vertex_count + 1, 4),
            "frame_counts": clip_frames,
            "clip_samples": [list(samples_per_clip)] if automatic else [[]],
        }, raw

    def geometry_payload(self):
        result, _ = self.make_result(vertex_count=2, samples_per_clip=(0.25, 0.5))
        raw = make_iqm(mesh_names=("Body", "Face"), clip_frames=2, clip_names=("Idle",))
        # Build a real sparse block for 2 vertices, one record on vertex 1.
        base = align_up(3, 4)
        geometry = bytearray(base * 4 + 32)
        struct.pack_into("<I", geometry, 0, 0)
        struct.pack_into("<I", geometry, 4, 0)
        struct.pack_into("<I", geometry, 8, 1)
        struct.pack_into("<I6fI", geometry, base * 4, 0, 1.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0)
        result["geometry"] = bytes(geometry)
        result["entry_base"] = base
        return raw, m.build_payload(2, result)

    def test_append_extension_preserves_base_and_reads_back(self):
        raw, payload = self.geometry_payload()
        out = m.append_iqm_extension(raw, payload)
        self.assertEqual(out[:20], raw[:20])
        self.assertEqual(out[24:116], raw[24:116])
        self.assertEqual(out[124:len(raw)], raw[124:])
        parsed = parse_embedded(out)
        self.assertEqual(parsed["names"], ["Auto", "Manual"])
        self.assertEqual(parsed["automatic_count"], 1)
        self.assertEqual(parsed["vertex_count"], 2)
        self.assertEqual(parsed["clips"][0][1], 2)
        self.assertEqual(parsed["samples"], (0.25, 0.5))
        self.assertEqual(parsed["records"][0][1], 0)
        self.assertEqual(parsed["records"][0][3], (0.0, 1.0, 0.0))

    def test_padding_boundary_base_words(self):
        for vertices, expected in [(3, 4), (4, 8)]:
            geometry, entry_base, _ = m.pack_sparse_geometry(
                {"morphs": [{"name": "M", "targets": [{"mesh_index": 0, "vertex_count": vertices,
                                                          "has_normal_deltas": False,
                                                          "position_offset_f32": 0}]}]},
                struct.pack("<%df" % (vertices * 3), *([1.0] * (vertices * 3))),
                [(0, vertices)], vertices, ["M"])
            self.assertEqual(entry_base, expected)
            self.assertEqual(struct.unpack_from("<I", geometry, vertices * 4)[0], vertices)
            self.assertEqual(len(geometry), expected * 4 + vertices * 32)

    def test_zero_and_normal_only_omission(self):
        vertices = 3
        data = struct.pack(
            "<18f",
            0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0, 0.0,  # positions v0, v1, v2
            0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0,  # normals v0, v1, v2
        )
        doc = {"morphs": [{"name": "M", "targets": [{"mesh_index": 0, "vertex_count": vertices,
                                                     "has_normal_deltas": True, "position_offset_f32": 0,
                                                     "normal_offset_f32": 9}]}]}
        geometry, entry_base, _ = m.pack_sparse_geometry(doc, data, [(0, vertices)], vertices, ["M"])
        offsets = struct.unpack_from("<%dI" % (vertices + 1), geometry, 0)
        self.assertEqual(offsets, (0, 0, 1, 1))
        control, p0, p1, p2, n0, n1, n2, zero = struct.unpack_from("<I6fI", geometry, entry_base * 4)
        self.assertEqual((control, p0, p1, p2, n0, n1, n2, zero), (0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0))

    def test_zero_automatic_sample_offsets(self):
        result, raw = self.make_result(names=("Manual",), automatic=0, samples_per_clip=())
        result["frame_counts"] = [2]
        result["clip_samples"] = [[]]
        result["geometry"] = struct.pack("<IIII", 0, 0, 0, 0)
        result["entry_base"] = 4
        payload = m.build_payload(2, result)
        parsed = parse_embedded(m.append_iqm_extension(raw, payload))
        self.assertEqual(parsed["clips"], [(parsed["samples_offset"], 0)])
        self.assertEqual(parsed["samples_count"], 0)

    def test_sections_overlap_header_overlap_and_padding_rejected(self):
        raw, original = self.geometry_payload()
        header = HEADER.unpack_from(original, 0)
        geometry_offset = header[11]
        names_offset = header[7]
        padding = bytearray(original)
        struct.pack_into("<I", padding, geometry_offset + 3 * 4, 1)
        with self.assertRaises(AssertionError):
            parse_embedded(m.append_iqm_extension(raw, bytes(padding)))
        in_header = bytearray(original)
        struct.pack_into("<I", in_header, 28, 0)
        with self.assertRaises(AssertionError):
            parse_embedded(m.append_iqm_extension(raw, bytes(in_header)))
        overlap = bytearray(original)
        struct.pack_into("<I", overlap, 40, names_offset)
        with self.assertRaises(AssertionError):
            parse_embedded(m.append_iqm_extension(raw, bytes(overlap)))

    def test_staged_verification_validates_header_alignment_and_payload_layout(self):
        raw, payload = self.geometry_payload()
        staged = m.append_iqm_extension(raw, payload)
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "staged.iqm"
            path.write_bytes(staged)
            m.verify_staged_iqm(path, payload)
            bad_size = bytearray(staged)
            struct.pack_into("<I", bad_size, 20, len(bad_size) - 4)
            path.write_bytes(bytes(bad_size))
            with self.assertRaises(m.ConversionError):
                m.verify_staged_iqm(path, payload)
            misaligned = bytearray(staged)
            node = struct.unpack_from("<I", misaligned, 120)[0]
            offset = struct.unpack_from("<I", misaligned, node + 8)[0]
            struct.pack_into("<I", misaligned, node + 8, offset - 4)
            path.write_bytes(bytes(misaligned))
            with self.assertRaises(m.ConversionError):
                m.verify_staged_iqm(path, payload)
            bad_payload = bytearray(payload)
            struct.pack_into("<I", bad_payload, 40, 0)
            path.write_bytes(m.append_iqm_extension(raw, bytes(bad_payload)))
            with self.assertRaises(m.ConversionError):
                m.verify_staged_iqm(path, bytes(bad_payload))

    def test_existing_extension_is_preserved(self):
        result, raw = self.make_result(names=("Manual",), automatic=0, samples_per_clip=())
        result["frame_counts"] = [2]
        result["clip_samples"] = [[]]
        result["geometry"] = struct.pack("<IIII", 0, 0, 0, 0)
        result["entry_base"] = 4
        payload = m.build_payload(2, result)
        # Add an unrelated extension node before converting.
        node_ofs = m.align_up(len(raw), 4)
        base = bytearray(raw)
        base.extend(b"\0" * (node_ofs - len(base)))
        base.extend(b"OTHR" + struct.pack("<III", 0, 0, 0))
        struct.pack_into("<I", base, 20, len(base))
        struct.pack_into("<II", base, 116, 1, node_ofs)
        out = m.append_iqm_extension(bytes(base), payload)
        found = m.find_extension_payloads(out)
        self.assertEqual(len(found), 1)
        self.assertEqual(parse_embedded(out)["names"], ["Manual"])
        with self.assertRaises(m.ConversionError):
            m.append_iqm_extension(out, payload)


if __name__ == "__main__":
    unittest.main()
