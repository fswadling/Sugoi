import contextlib
import io
import json
import struct
import sys
import tempfile
import unittest
from hashlib import sha256
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import morphs_to_sugoi as m
from check_cast import reference
from test_embedded_iqm import make_iqm, parse_embedded

SMALLEST_NORMAL = struct.unpack("<f", struct.pack("<I", 0x00800000))[0]
SMALLEST_SUBNORMAL = struct.unpack("<f", struct.pack("<I", 0x00000001))[0]


def v1_source(count, modes=None):
    modes = modes or {}
    data = bytearray()
    morphs = []
    for i in range(count):
        name = f"M{i}"
        mode = modes.get(name, "normal")
        targets = []
        if mode != "empty":
            if mode in ("zero", "normal_only", "tiny_normal", "subnormal_normal"):
                pos = (0.0, 0.0, 0.0)
            elif mode == "tiny_pos":
                pos = (SMALLEST_NORMAL, 0.0, 0.0)
            elif mode == "subnormal_pos":
                pos = (SMALLEST_SUBNORMAL, 0.0, 0.0)
            else:
                pos = (1.0, 0.0, 0.0)
            has_normal = mode in ("normal_only", "tiny_normal", "subnormal_normal")
            position_offset = len(data) // 4
            data.extend(struct.pack("<3f", *pos))
            normal_offset = 0
            if has_normal:
                normal = ((0.0, 1.0, 0.0) if mode == "normal_only" else
                          (0.0, SMALLEST_NORMAL, 0.0) if mode == "tiny_normal" else
                          (0.0, SMALLEST_SUBNORMAL, 0.0))
                normal_offset = len(data) // 4
                data.extend(struct.pack("<3f", *normal))
            targets.append(dict(mesh_index=0, vertex_count=1, has_normal_deltas=has_normal,
                                position_offset_f32=position_offset,
                                normal_offset_f32=normal_offset))
        morphs.append(dict(name=name, targets=targets))
    doc = dict(version=1, source="actor.iqm", binary="morphs.bin", morphs=morphs)
    return doc, bytes(data), [(0, 1)], 1


def v2_source(count, linked=True, linked_members=2, modes=None):
    modes = modes or {}
    data = bytearray()
    morphs = []
    auto_members = []
    mesh_names = ["Body"]
    use_linked = linked and count >= 1
    manual_count = count - (1 if use_linked else 0)
    if use_linked:
        members = [dict(object=f"Auto{i}", key="Fit") for i in range(linked_members)]
        coverage, targets = [], []
        for j, pair in enumerate(members):
            payload = struct.pack("<3f", 1, 0, 0)
            offset = len(data) // 4
            data.extend(payload)
            cov = dict(object=pair["object"], mesh_index=j, vertex_count=1,
                       position_sha256=sha256(payload).hexdigest())
            coverage.append(cov)
            targets.append(dict(object=pair["object"], mesh_index=j, vertex_count=1,
                                has_normal_deltas=False, position_offset_f32=offset,
                                normal_offset_f32=0))
        morphs.append(dict(name="Linked", owner="Clip", members=members,
                           targets=targets, geometry_coverage=coverage))
        auto_members = members
        mesh_names = [pair["object"] for pair in members]
    for i in range(manual_count):
        name = f"M{i}"
        mode = modes.get(name, "normal")
        targets = []
        if mode != "empty":
            if mode in ("zero", "normal_only", "tiny_normal", "subnormal_normal"):
                pos = (0.0, 0.0, 0.0)
            elif mode == "tiny_pos":
                pos = (SMALLEST_NORMAL, 0.0, 0.0)
            elif mode == "subnormal_pos":
                pos = (SMALLEST_SUBNORMAL, 0.0, 0.0)
            else:
                pos = (1.0, 0.0, 0.0)
            has_normal = mode in ("normal_only", "tiny_normal", "subnormal_normal")
            position_offset = len(data) // 4
            data.extend(struct.pack("<3f", *pos))
            normal_offset = 0
            if has_normal:
                normal = ((0.0, 1.0, 0.0) if mode == "normal_only" else
                          (0.0, SMALLEST_NORMAL, 0.0) if mode == "tiny_normal" else
                          (0.0, SMALLEST_SUBNORMAL, 0.0))
                normal_offset = len(data) // 4
                data.extend(struct.pack("<3f", *normal))
            targets.append(dict(object="Face", mesh_index=0, vertex_count=1,
                                has_normal_deltas=has_normal,
                                position_offset_f32=position_offset,
                                normal_offset_f32=normal_offset))
        morphs.append(dict(name=name, owner="Manual",
                           members=[dict(object="Face", key=name)],
                           targets=targets, geometry_coverage=[]))
    frame_count = 2
    tracks = []
    for pair in auto_members:
        offset = len(data) // 4
        data.extend(struct.pack("<2f", 0.25, 0.5))
        tracks.append(dict(member=pair, offset_f32=offset, count=frame_count))
    raw = make_iqm(mesh_names, clip_frames=frame_count, clip_names=("Idle",))
    doc = dict(version=2, source="actor.iqm", binary="morphs.bin",
               vertex_count=len(mesh_names), morphs=morphs,
               required_members=auto_members,
               clips=[dict(index=0, name="Idle", first_frame=0,
                           frame_count=frame_count, fps=24, tracks=tracks)],
               iqm_sha256=sha256(raw).hexdigest(),
               data_sha256=sha256(bytes(data)).hexdigest())
    meshes = [(i, 1) for i in range(len(mesh_names))]
    args = SimpleNamespace(automatic_only=False, morphs=None, list_morphs=False,
                           data_name="morphs.bin")
    return doc, raw, bytes(data), meshes, len(mesh_names), args


def v2_auto_source(count):
    mesh_names = [f"Auto{i:03d}" for i in range(count)]
    data = bytearray()
    morphs = []
    required = []
    for i in range(count):
        pair = dict(object=f"Auto{i:03d}", key="Fit")
        payload = struct.pack("<3f", 1, 0, 0)
        offset = len(data) // 4
        data.extend(payload)
        cov = dict(object=pair["object"], mesh_index=i, vertex_count=1,
                   position_sha256=sha256(payload).hexdigest())
        morphs.append(dict(name=f"Auto{i:03d}", owner="Clip", members=[pair],
                           targets=[dict(object=pair["object"], mesh_index=i, vertex_count=1,
                                         has_normal_deltas=False, position_offset_f32=offset,
                                         normal_offset_f32=0)],
                           geometry_coverage=[cov]))
        required.append(pair)
    tracks = []
    for pair in required:
        offset = len(data) // 4
        data.extend(struct.pack("<2f", 0.25, 0.5))
        tracks.append(dict(member=pair, offset_f32=offset, count=2))
    raw = make_iqm(mesh_names, clip_frames=2, clip_names=("Idle",))
    doc = dict(version=2, source="actor.iqm", binary="morphs.bin", vertex_count=count,
               morphs=morphs, required_members=required,
               clips=[dict(index=0, name="Idle", first_frame=0, frame_count=2, fps=24,
                           tracks=tracks)],
               iqm_sha256=sha256(raw).hexdigest(),
               data_sha256=sha256(bytes(data)).hexdigest())
    meshes = [(i, 1) for i in range(count)]
    args = SimpleNamespace(automatic_only=False, morphs=None, list_morphs=False,
                           data_name="morphs.bin")
    return doc, raw, bytes(data), meshes, count, args


def invoke(argv):
    out, errors = io.StringIO(), io.StringIO()
    with patch.object(sys, "argv", argv), contextlib.redirect_stdout(out), \
            contextlib.redirect_stderr(errors):
        code = m.main()
    return code, out.getvalue(), errors.getvalue()


def write_source(root, doc, raw, data, iqm_name="actor.iqm"):
    root.mkdir(parents=True, exist_ok=True)
    source = root / "morphs.json"
    source.write_text(json.dumps(doc))
    (root / "morphs.bin").write_bytes(data)
    iqm = root / iqm_name
    iqm.write_bytes(raw)
    return source, iqm


class MorphTests(unittest.TestCase):
    def test_reference(self):
        data = reference(Path(__file__).resolve().parents[2] / "specs/106-animated-morph-targets/seated-reference.csv")
        self.assertEqual(data["Akane", "SitDown", 26], 0.513381)

    def test_clips(self):
        b = bytearray(124)
        struct.pack_into("<II", b, 28, 9, 124)
        struct.pack_into("<II", b, 84, 2, 133)
        b += b"Idle\0Sit\0" + struct.pack("<IIIfI", 0, 0, 1, 24, 0) + struct.pack("<IIIfI", 5, 1, 2, 24, 0)
        self.assertEqual(m.clip_table(b), [("Idle", 0, 1, 24), ("Sit", 1, 2, 24)])
        with self.assertRaises(m.ConversionError):
            m.clip_table(b[:-1])


class EmbeddedConversionTests(unittest.TestCase):
    def test_v1_conversion_embeds_controls(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(2)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, out, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 0, errors)
            self.assertFalse((root / "actor.morphs").exists())
            parsed = parse_embedded(iqm.read_bytes())
            self.assertEqual(parsed["names"], ["M0", "M1"])
            self.assertEqual(parsed["automatic_count"], 0)
            self.assertEqual(len(parsed["records"]), 2)

    def test_v2_conversion_embeds_auto_and_manual_with_tracks(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, raw, data, _, _, _ = v2_source(3)
            source, iqm = write_source(root, doc, raw, data)
            code, out, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 0, errors)
            parsed = parse_embedded(iqm.read_bytes())
            self.assertEqual(parsed["names"], ["Linked", "M0", "M1"])
            self.assertEqual(parsed["automatic_count"], 1)
            self.assertEqual(parsed["samples"], (0.25, 0.5))

    def test_list_morphs_does_not_write_or_change_iqm(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, raw, data, _, _, _ = v2_source(2)
            source, iqm = write_source(root, doc, raw, data)
            code, out, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "--list-morphs"])
            self.assertEqual(code, 0, errors)
            self.assertEqual(iqm.read_bytes(), raw)
            self.assertFalse((root / "actor.morphs").exists())

    def test_zero_controls_leave_base_model_unchanged(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(0)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 0, errors)
            self.assertEqual(iqm.read_bytes(), raw)

    def test_empty_manual_selection_is_skipped(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(2, modes={"M1": "empty"})
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 0, errors)
            self.assertEqual(parse_embedded(iqm.read_bytes())["names"], ["M0"])

    def test_tiny_and_normal_only_values_are_retained(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(2, modes={"M0": "normal_only", "M1": "subnormal_pos"})
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 0, errors)
            parsed = parse_embedded(iqm.read_bytes())
            self.assertEqual(len(parsed["records"]), 2)
            self.assertAlmostEqual(parsed["records"][0][3][1], 1.0)
            self.assertEqual(parsed["records"][1][2][0], SMALLEST_SUBNORMAL)

    def test_in_place_extension_rejects_reconversion(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(1)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, _, _ = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 0)
            before = iqm.read_bytes()
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 1)
            self.assertIn("already contains a SUGM", errors)
            self.assertEqual(iqm.read_bytes(), before)

    def test_distinct_output_requires_force_and_failure_preserves_output(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(1)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            out = root / "out.iqm"
            out.write_bytes(b"previous")
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "-o", str(out)])
            self.assertEqual(code, 1)
            self.assertIn("--force", errors)
            self.assertEqual(out.read_bytes(), b"previous")
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "-o", str(out), "--force"])
            self.assertEqual(code, 0, errors)
            self.assertTrue(parse_embedded(out.read_bytes())["names"])

    def test_invalid_selection_preserves_existing_output(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(2)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            before = iqm.read_bytes()
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "--morphs", "Nope"])
            self.assertEqual(code, 1)
            self.assertIn("unknown morph", errors)
            self.assertEqual(iqm.read_bytes(), before)

    def test_129_controls_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(129)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 1)
            self.assertIn("exceed 128", errors)

    def test_v2_identity_mismatch_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, raw, data, _, _, _ = v2_source(2)
            doc["iqm_sha256"] = "0" * 64
            source, iqm = write_source(root, doc, raw, data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 1)
            self.assertIn("stale IQM identity", errors)
            self.assertEqual(iqm.read_bytes(), raw)

    def test_v2_automatic_only_keeps_required_controls(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, raw, data, _, _, _ = v2_source(3)
            source, iqm = write_source(root, doc, raw, data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "--automatic-only"])
            self.assertEqual(code, 0, errors)
            parsed = parse_embedded(iqm.read_bytes())
            self.assertEqual(parsed["names"], ["Linked"])
            self.assertEqual(parsed["automatic_count"], 1)

    def test_v1_rejects_invalid_binary_coverage(self):
        for change, reason in [("overlap", "binary coverage"), ("gap", "binary coverage"),
                               ("trailing", "unclaimed trailing")]:
            with self.subTest(change=change), tempfile.TemporaryDirectory() as tmp:
                root = Path(tmp)
                doc, data, _, _ = v1_source(2)
                if change == "overlap":
                    doc["morphs"][1]["targets"][0]["position_offset_f32"] = 0
                elif change == "gap":
                    doc["morphs"][1]["targets"][0]["position_offset_f32"] = 6
                    data = data + bytes(12)
                else:
                    data = data + bytes(4)
                raw = make_iqm()
                source, iqm = write_source(root, doc, raw, data)
                code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
                self.assertEqual(code, 1)
                self.assertIn(reason, errors)
                self.assertEqual(iqm.read_bytes(), raw)

    def test_v1_rejects_invalid_iqm_tables(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(1)
            raw = bytearray(make_iqm())
            struct.pack_into("<I", raw, 20, len(raw) - 4)
            source, iqm = write_source(root, doc, bytes(raw), data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 1)
            self.assertIn("IQM size mismatch", errors)
            self.assertEqual(iqm.read_bytes(), bytes(raw))
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(1)
            raw = bytearray(make_iqm())
            count, ofs = struct.unpack_from("<II", raw, 84)
            self.assertEqual(count, 1)
            struct.pack_into("<I", raw, ofs + 8, 5)
            source, iqm = write_source(root, doc, bytes(raw), data)
            code, _, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 1)
            self.assertIn("frames outside IQM", errors)
            self.assertEqual(iqm.read_bytes(), bytes(raw))

    def test_v1_selection_listing_and_automatic_only(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(3)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, out, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "--list-morphs"])
            self.assertEqual(code, 0, errors)
            self.assertEqual(iqm.read_bytes(), raw)
            self.assertIn("M0", out)
            self.assertIn("M2", out)
            code, out, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "--automatic-only"])
            self.assertEqual(code, 0, errors)
            self.assertEqual(iqm.read_bytes(), raw)
            self.assertEqual(m.find_extension_payloads(iqm.read_bytes()), [])
            code, out, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm), "--morphs", "M2,M0"])
            self.assertEqual(code, 0, errors)
            parsed = parse_embedded(iqm.read_bytes())
            self.assertEqual(parsed["names"], ["M2", "M0"])

    def test_128_controls_accepted(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc, data, _, _ = v1_source(128)
            raw = make_iqm()
            source, iqm = write_source(root, doc, raw, data)
            code, out, errors = invoke(["morphs_to_sugoi.py", str(source), str(iqm)])
            self.assertEqual(code, 0, errors)
            parsed = parse_embedded(iqm.read_bytes())
            self.assertEqual(len(parsed["names"]), 128)
            self.assertEqual(parsed["names"][0], "M0")
            self.assertEqual(parsed["names"][-1], "M127")


if __name__ == "__main__":
    unittest.main()
