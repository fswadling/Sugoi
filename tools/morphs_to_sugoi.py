#!/usr/bin/env python3
"""Convert raw morph intermediates into a single self-contained IQM model.

`iqm_export_with_morphs.py` (and `extract_gltf_morphs.py`) emit scratch raw data:

    morphs.json   metadata, with targets addressed by IQM mesh index
    morphs.bin    little-endian float32 position/normal deltas

This shared conversion step validates the source, packs the sparse deformation
block and flat automatic sample block, and appends a `SUGM` extension to the
base IQM. The result is a valid IQM v2 model with no morph sidecar. See
specs/109-embedded-morph-data/contracts/iqm-morph-extension.md.

Automatic controls occupy the first slots. Manual controls default to every
usable manual key; pass --morphs to choose an ordered subset or --automatic-only
to keep corrections alone. Exact-empty manual keys are skipped and reported.
The combined limit is 128.

Examples:

    # See what the exporter produced
    python3 tools/morphs_to_sugoi.py assets/actors/Akane/morphs.json \
        assets/actors/Akane/Akane.iqm --list-morphs

    # Convert in place to one embedded IQM
    python3 tools/morphs_to_sugoi.py assets/actors/Akane/morphs.json \
        assets/actors/Akane/Akane.iqm \
        --morphs Fcl_ALL_Neutral,Fcl_ALL_Joy,Fcl_ALL_Angry,Fcl_ALL_Sorrow,Fcl_ALL_Surprised,Fcl_ALL_Fun,Fcl_EYE_Close,Fcl_MTH_A
"""

from __future__ import annotations

import argparse
import json, contextlib, tempfile, hashlib, math
import os
import struct
import sys
from pathlib import Path
from typing import Any

# Mirrors Gpu.MorphsMax in render/Gpu.fs; a morph index is a shader weight slot.
MAX_MORPHS = 128

IQM_MAGIC = b"INTERQUAKEMODEL\x00"
IQM_VERSION = 2
IQM_HEADER_FILESIZE = 20        # filesize
IQM_HEADER_MESHES = 36          # num_meshes
IQM_HEADER_MESH_OFFSET = 40     # ofs_meshes
IQM_HEADER_VERTEXES = 48        # num_vertexes
IQM_HEADER_EXTENSIONS = 116     # num_extensions
IQM_HEADER_EXTENSION_OFFSET = 120  # ofs_extensions
IQM_MESH_STRUCT = struct.Struct("<6I")
IQM_MESH_FIRST_VERTEX = 2       # field index within the mesh struct
IQM_MESH_NUM_VERTEXES = 3

EXT_FOURCC = b"SUGM"
PAYLOAD_MAGIC = b"SUGM"
PAYLOAD_VERSION = 1
SUGM_HEADER = struct.Struct("<4s15I")  # 64 bytes
EXT_NODE = struct.Struct("<4I")        # name, num_data, ofs_data, ofs_extensions


class ConversionError(RuntimeError):
    pass


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Convert morphs.json/morphs.bin into a single self-contained IQM."
    )
    parser.add_argument("morphs_json", help="Path to the exporter's morphs.json")
    parser.add_argument("iqm", help="The base IQM exported with that morphs.json")
    parser.add_argument(
        "-o",
        "--out",
        help="Output IQM (default: replace the input IQM atomically)",
    )
    parser.add_argument(
        "--morphs",
        help=(
            "Comma-separated manual morph names to include, in control order. "
            "Defaults to every usable manual morph."
        ),
    )
    parser.add_argument(
        "--list-morphs",
        action="store_true",
        help="List the morph names in the JSON and exit without writing",
    )
    parser.add_argument(
        "--force",
        action="store_true",
        help="Overwrite an existing -o output path distinct from the input IQM",
    )
    parser.add_argument("--automatic-only", action="store_true")
    args = parser.parse_args()
    if args.automatic_only and args.morphs is not None:
        parser.error("--automatic-only conflicts with --morphs")
    return args


def load_json(path: Path) -> dict[str, Any]:
    # Inspect each object independently before json can discard repeated names.
    def unique_fields(pairs):
        fields = {}
        for key, value in pairs:
            if key in fields:
                raise ConversionError(f"{path}: duplicate JSON field {key!r}")
            fields[key] = value
        return fields

    try:
        return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=unique_fields)
    except FileNotFoundError as exc:
        raise ConversionError(f"morphs JSON not found: {path}") from exc
    except json.JSONDecodeError as exc:
        raise ConversionError(f"failed to parse morphs JSON: {path}: {exc}") from exc


def read_iqm_meshes(path: Path) -> tuple[int, list[tuple[int, int]]]:
    """Return (num_vertexes, [(first_vertex, num_vertexes), ...]) from an IQM."""
    try:
        data = path.read_bytes()
    except FileNotFoundError as exc:
        raise ConversionError(f"IQM not found: {path}") from exc

    if len(data) < 124:
        raise ConversionError(f"IQM is too short: {path}")
    if data[:16] != IQM_MAGIC:
        raise ConversionError(f"not an IQM file: {path}")
    version = struct.unpack_from("<I", data, 16)[0]
    if version != IQM_VERSION:
        raise ConversionError(f"unsupported IQM version {version} (expected {IQM_VERSION})")

    num_meshes = struct.unpack_from("<I", data, IQM_HEADER_MESHES)[0]
    ofs_meshes = struct.unpack_from("<I", data, IQM_HEADER_MESH_OFFSET)[0]
    num_vertexes = struct.unpack_from("<I", data, IQM_HEADER_VERTEXES)[0]

    meshes: list[tuple[int, int]] = []
    for i in range(num_meshes):
        offset = ofs_meshes + i * IQM_MESH_STRUCT.size
        if offset + IQM_MESH_STRUCT.size > len(data):
            raise ConversionError(f"IQM mesh table runs past the file at mesh {i}")
        fields = IQM_MESH_STRUCT.unpack_from(data, offset)
        meshes.append(
            (fields[IQM_MESH_FIRST_VERTEX], fields[IQM_MESH_NUM_VERTEXES])
        )
    return num_vertexes, meshes


def choose_morphs(available: list[str], requested: str | None) -> list[str]:
    if requested is None:
        return list(available)
    chosen = [name.strip() for name in requested.split(",") if name.strip()]
    missing = [name for name in chosen if name not in available]
    if missing:
        raise ConversionError(
            "unknown morph(s): %s\navailable:\n  %s"
            % (", ".join(missing), "\n  ".join(available))
        )
    duplicates = sorted({name for name in chosen if chosen.count(name) > 1})
    if duplicates:
        raise ConversionError(
            "--morphs names duplicate morph(s) more than once: %s" % ", ".join(duplicates)
        )
    return chosen


def read_deltas(
    data: bytes, source_offset: int, vertex_count: int, label: str
) -> list[float]:
    count = vertex_count * 3
    byte_offset = source_offset * 4
    if source_offset < 0 or byte_offset + count * 4 > len(data):
        raise ConversionError(
            "%s offset %d + %d floats runs past the %d-float data file"
            % (label, source_offset, count, len(data) // 4)
        )
    return list(struct.unpack_from("<%df" % count, data, byte_offset))


def validate_legacy(doc):
    if type(doc.get("version")) is not int or doc["version"] != 1:
        raise ConversionError("expected a v1 manual morph document")
    if ("required_members" in doc or "clips" in doc or
            any(isinstance(m, dict) and m.get("owner") == "Clip"
                for m in doc.get("morphs", []))):
        raise ConversionError("v1 cannot contain animated controls or tracks. Re-export as v2.")


def inspect_source(doc, data, meshes, num_vertexes, version, context=""):
    """Validate every declared control's targets before selection or eligibility.

    Returns (names in source order, names whose stored changes are all exactly
    zero across every target). Nonfinite data, malformed offsets, invalid mesh
    coverage and overlapping ranges inside one control fail loudly.
    """
    prefix = f"{context}: " if context else ""
    morphs = doc.get("morphs")
    require(isinstance(morphs, list), f"{prefix}version {version}: morphs must be a list")
    names: list[str] = []
    empty: list[str] = []
    blocks: list[tuple[int, int]] = []
    for index, morph in enumerate(morphs):
        require(isinstance(morph, dict),
                f"{prefix}version {version}: control {index} is not an object")
        name = morph.get("name")
        require(isinstance(name, str) and name.strip(),
                f"{prefix}version {version}: control {index}: invalid name")
        require(name not in names, f"{prefix}version {version}: duplicate control {name}")
        targets = morph.get("targets")
        require(isinstance(targets, list), f"{prefix}version {version}: {name}: missing targets")
        ranges: list[tuple[int, int]] = []
        nonzero = False
        for target in targets:
            require(isinstance(target, dict), f"{prefix}version {version}: {name}: invalid target")
            mesh_index = target.get("mesh_index")
            vertex_count = target.get("vertex_count")
            require(type(mesh_index) is int and 0 <= mesh_index < len(meshes),
                    f"{prefix}version {version}: {name}: invalid mesh {mesh_index}")
            first_vertex, mesh_count = meshes[mesh_index]
            require(type(vertex_count) is int and vertex_count == mesh_count and vertex_count > 0,
                    f"{prefix}version {version}: {name}: invalid vertex count {vertex_count} "
                    f"for mesh {mesh_index}")
            require(first_vertex + vertex_count <= num_vertexes and
                    all(first_vertex >= b or first_vertex + vertex_count <= a for a, b in ranges),
                    f"{prefix}version {version}: {name}: overlapping or invalid mesh {mesh_index}")
            ranges.append((first_vertex, first_vertex + vertex_count))
            normals = target.get("has_normal_deltas")
            require(type(normals) is bool,
                    f"{prefix}version {version}: {name}: invalid normal metadata")
            normal_offset = target.get("normal_offset_f32", 0)
            require(type(normal_offset) is int,
                    f"{prefix}version {version}: {name}: invalid normal offset")
            channels = [("position", target.get("position_offset_f32"))]
            if normals:
                channels.append(("normal", normal_offset))
            for channel, offset in channels:
                require(type(offset) is int,
                        f"{prefix}version {version}: {name}: invalid {channel} offset")
                label = f"{prefix}version {version}: morph '{name}' mesh {mesh_index} {channel}"
                values = read_deltas(data, offset, vertex_count, label)
                require(all(map(math.isfinite, values)),
                        f"{prefix}version {version}: {name}: nonfinite {channel} data "
                        f"on mesh {mesh_index}")
                blocks.append((offset, offset + vertex_count * 3))
                nonzero = nonzero or any(values)
        names.append(name)
        if not nonzero:
            empty.append(name)
    end = 0
    for start, limit in sorted(blocks):
        require(start == end,
                f"{prefix}version {version}: binary coverage "
                f"{'overlaps' if start < end else 'has a gap'} at float {end}")
        end = limit
    require(end * 4 == len(data),
            f"{prefix}version {version}: binary has {len(data) // 4 - end} unclaimed trailing floats")
    return names, empty


def select_manual(names, empty, explicit, automatic_only):
    """Return (usable selected names, skipped empty selected names)."""
    if automatic_only:
        return [], []
    empty_set = set(empty)
    requested = list(names) if explicit is None else explicit
    usable = [name for name in requested if name not in empty_set]
    skipped = [name for name in requested if name in empty_set]
    return usable, skipped


def report_counts(required, selected, skipped, remaining, excess):
    print("Skipped empty manual keys:", ", ".join(skipped) or "(none)")
    print("Required controls:", required)
    print("Selected manual controls:", selected)
    print("Remaining manual allowance:", remaining)
    if excess:
        print("Excess controls:", excess)


def align_up(value: int, alignment: int) -> int:
    return (value + alignment - 1) // alignment * alignment


def pack_sparse_geometry(
    doc: dict[str, Any],
    data: bytes,
    meshes: list[tuple[int, int]],
    num_vertexes: int,
    chosen: list[str],
) -> tuple[bytes, int, int]:
    """Pack selected controls into the shader's sparse geometry block."""
    by_name = {morph["name"]: morph for morph in doc.get("morphs", [])}
    entries: list[list[tuple[int, float, float, float, float, float, float]]] = [
        [] for _ in range(num_vertexes)
    ]
    target_count = 0

    for control, name in enumerate(chosen):
        morph = by_name[name]
        targets = morph.get("targets", [])
        if not targets:
            raise ConversionError("morph '%s' has no targets" % name)
        for target in targets:
            mesh_index = target["mesh_index"]
            if mesh_index < 0 or mesh_index >= len(meshes):
                raise ConversionError(
                    "morph '%s': mesh_index %d is outside the IQM's %d meshes"
                    % (name, mesh_index, len(meshes))
                )
            first_vertex, mesh_vertex_count = meshes[mesh_index]
            vertex_count = target["vertex_count"]
            if vertex_count != mesh_vertex_count:
                raise ConversionError(
                    "morph '%s': target has %d vertices but IQM mesh %d has %d"
                    % (name, vertex_count, mesh_index, mesh_vertex_count)
                )
            if first_vertex + vertex_count > num_vertexes:
                raise ConversionError(
                    "morph '%s': mesh %d range [%d, %d) is outside the IQM's %d vertices"
                    % (
                        name,
                        mesh_index,
                        first_vertex,
                        first_vertex + vertex_count,
                        num_vertexes,
                    )
                )
            positions = read_deltas(
                data,
                target["position_offset_f32"],
                vertex_count,
                "morph '%s' position" % name,
            )
            require(all(map(math.isfinite, positions)),
                    "morph '%s': nonfinite position data" % name)
            normals = (
                read_deltas(
                    data,
                    target["normal_offset_f32"],
                    vertex_count,
                    "morph '%s' normal" % name,
                )
                if target["has_normal_deltas"]
                else None
            )
            if normals is not None:
                require(all(map(math.isfinite, normals)),
                        "morph '%s': nonfinite normal data" % name)
            for i in range(vertex_count):
                p = positions[i * 3 : i * 3 + 3]
                n = normals[i * 3 : i * 3 + 3] if normals is not None else (0.0, 0.0, 0.0)
                if any(p) or any(n):
                    entries[first_vertex + i].append(
                        (control, p[0], p[1], p[2], n[0], n[1], n[2])
                    )
            target_count += 1

    base_words = align_up(num_vertexes + 1, 4)
    pair_count = sum(len(vertex_entries) for vertex_entries in entries)
    output = bytearray(base_words * 4 + pair_count * 32)
    offset = 0
    for v in range(num_vertexes):
        struct.pack_into("<I", output, v * 4, offset)
        offset += len(entries[v])
    struct.pack_into("<I", output, num_vertexes * 4, offset)
    record = 0
    for vertex_entries in entries:
        for control, p0, p1, p2, n0, n1, n2 in vertex_entries:
            struct.pack_into(
                "<I6fI", output, base_words * 4 + record * 32,
                control, p0, p1, p2, n0, n1, n2, 0,
            )
            record += 1
    return bytes(output), base_words, target_count


def convert(doc, data, meshes, num_vertexes, chosen, clip_frames):
    validate_legacy(doc)
    context = "version 1"
    names, empty = inspect_source(doc, data, meshes, num_vertexes, 1)
    require(len(set(chosen)) == len(chosen), f"{context}: duplicate selection")
    unknown = [name for name in chosen if name not in names]
    require(not unknown, f"{context}: unknown control(s): {', '.join(unknown)}")
    usable, _ = select_manual(names, empty, chosen, False)
    if len(usable) > MAX_MORPHS:
        excess = len(usable) - MAX_MORPHS
        raise ConversionError(
            f"{context}: required 0, selected {len(usable)}, remaining "
            f"{MAX_MORPHS - len(usable)}, excess {excess}; "
            f"{len(usable)} manual controls exceed {MAX_MORPHS}: {', '.join(usable)}"
        )
    geometry, entry_base, _ = pack_sparse_geometry(doc, data, meshes, num_vertexes, usable)
    frame_counts = list(clip_frames)
    return {
        "vertex_count": num_vertexes,
        "names": usable,
        "automatic_count": 0,
        "geometry": geometry,
        "entry_base": entry_base,
        "frame_counts": frame_counts,
        "clip_samples": [[] for _ in frame_counts],
    }


def build_payload(
    vertex_count: int,
    result: dict[str, Any],
) -> bytes:
    """Build the version-1 SUGM payload for a conversion result."""
    names = result["names"]
    automatic_count = result["automatic_count"]
    geometry = result["geometry"]
    entry_base = result["entry_base"]
    frame_counts = result["frame_counts"]
    clip_samples = result["clip_samples"]
    morph_count = len(names)
    clip_count = len(frame_counts)
    require(morph_count <= MAX_MORPHS, "morph count exceeds capacity")
    require(0 <= automatic_count <= morph_count, "invalid automatic count")
    require(len(clip_samples) == clip_count, "clip sample count mismatch")
    expected_base = align_up(vertex_count + 1, 4)
    require(entry_base == expected_base, "invalid geometry entry base")
    require(len(geometry) >= entry_base * 4 and (len(geometry) - entry_base * 4) % 32 == 0,
            "invalid geometry length")

    name_blob = bytearray()
    local_offsets: list[int] = []
    seen: set[str] = set()
    for name in names:
        require(isinstance(name, str) and name.strip(), "invalid control name")
        require(name not in seen, "duplicate control name %r" % name)
        seen.add(name)
        local_offsets.append(len(name_blob))
        name_blob.extend(name.encode("utf-8") + b"\0")

    header_size = SUGM_HEADER.size
    name_offsets_offset = align_up(header_size, 4)
    names_offset = align_up(name_offsets_offset + morph_count * 4, 4)
    names_length = len(name_blob)
    clips_offset = align_up(names_offset + names_length, 4)
    geometry_offset = align_up(clips_offset + clip_count * 8, 16)
    geometry_length = len(geometry)
    samples_offset = align_up(geometry_offset + geometry_length, 16)

    clip_records: list[tuple[int, int]] = []
    sample_floats: list[float] = []
    running = 0
    for i, (frames, samples) in enumerate(zip(frame_counts, clip_samples)):
        expected = frames * automatic_count
        require(len(samples) == expected,
                "clip %d sample count mismatch (%d, expected %d)" % (i, len(samples), expected))
        if automatic_count == 0:
            clip_records.append((samples_offset, 0))
        else:
            clip_records.append((samples_offset + running, len(samples)))
            running += len(samples) * 4
            sample_floats.extend(samples)
    samples_count = len(sample_floats)
    sample_bytes = struct.pack("<%df" % samples_count, *sample_floats) if samples_count else b""
    byte_length = align_up(samples_offset + len(sample_bytes), 4)
    output = bytearray(byte_length)

    output[names_offset : names_offset + names_length] = name_blob
    for i, local in enumerate(local_offsets):
        struct.pack_into("<I", output, name_offsets_offset + i * 4, names_offset + local)
    for i, (offset, count) in enumerate(clip_records):
        struct.pack_into("<II", output, clips_offset + i * 8, offset, count)
    output[geometry_offset : geometry_offset + geometry_length] = geometry
    if sample_bytes:
        output[samples_offset : samples_offset + len(sample_bytes)] = sample_bytes

    SUGM_HEADER.pack_into(
        output, 0, PAYLOAD_MAGIC, PAYLOAD_VERSION, byte_length,
        vertex_count, morph_count, automatic_count,
        name_offsets_offset, names_offset, names_length,
        clip_count, clips_offset,
        geometry_offset, geometry_length, entry_base,
        samples_offset, samples_count,
    )
    return bytes(output)


def append_iqm_extension(base: bytes, payload: bytes) -> bytes:
    """Append a SUGM extension node and payload without disturbing base IQM bytes."""
    require(len(base) >= 124 and base[:16] == IQM_MAGIC, "not an IQM file")
    require(struct.unpack_from("<I", base, 16)[0] == IQM_VERSION,
            "unsupported IQM version")
    num_ext, ofs_ext = struct.unpack_from("<II", base, IQM_HEADER_EXTENSIONS)
    node = ofs_ext
    last = None
    seen: set[int] = set()
    if num_ext == 0:
        require(ofs_ext == 0, "invalid IQM extension table")
    for _ in range(num_ext):
        require(node != 0 and node + EXT_NODE.size <= len(base),
                "invalid IQM extension node")
        require(node not in seen, "cyclic IQM extension list")
        seen.add(node)
        name = bytes(base[node : node + 4])
        num_data, ofs_data, next_ofs = struct.unpack_from("<III", base, node + 4)
        require(name != EXT_FOURCC, "IQM already contains a SUGM morph extension")
        require(ofs_data + num_data <= len(base), "invalid IQM extension data")
        last = node
        node = next_ofs
    require(node == 0, "invalid IQM extension list")

    node_ofs = align_up(len(base), 4)
    payload_ofs = align_up(node_ofs + EXT_NODE.size, 16)
    output = bytearray(base)
    output.extend(b"\0" * (node_ofs - len(output)))
    output.extend(b"\0" * EXT_NODE.size)
    output.extend(b"\0" * (payload_ofs - len(output)))
    output.extend(payload)
    struct.pack_into("<I", output, IQM_HEADER_FILESIZE, len(output))
    struct.pack_into("<II", output, IQM_HEADER_EXTENSIONS, num_ext + 1,
                     ofs_ext if num_ext else node_ofs)
    if last is not None:
        struct.pack_into("<I", output, last + 12, node_ofs)
    output[node_ofs : node_ofs + 4] = EXT_FOURCC
    struct.pack_into("<III", output, node_ofs + 4, len(payload), payload_ofs, 0)
    return bytes(output)


def require(ok, reason):
    if not ok:
        raise ConversionError(reason)


def clip_table(raw):
    require(len(raw) >= 124, "short IQM")
    size, text = struct.unpack_from("<II", raw, 28)
    count, start = struct.unpack_from("<II", raw, 84)
    require(text + size <= len(raw) and start + count * 20 <= len(raw), "truncated IQM table")
    clips = []
    names = set()
    for i in range(count):
        off, first, frames, fps, _ = struct.unpack_from("<IIIfI", raw, start + i * 20)
        end = raw.find(b"\0", text + off)
        require(end > text + off, f"invalid IQM clip name {i}")
        name = raw[text+off:end].decode()
        require(name.strip() and name not in names and frames and 0 < fps < math.inf,
                f"invalid or duplicate clip {name}")
        names.add(name)
        clips.append((name, first, frames, fps))
    return clips


def validate_tables(raw, doc, meshes, vertices):
    size, text = struct.unpack_from("<II", raw, 28)
    start, = struct.unpack_from("<I", raw, 40)
    frames, = struct.unpack_from("<I", raw, 92)
    require(struct.unpack_from("<I", raw, 20)[0] == len(raw), "IQM size mismatch")
    require(text+size <= len(raw) and vertices > 0 and meshes, "invalid IQM tables")
    names = []
    for i,(first,count) in enumerate(meshes):
        require(count > 0 and first+count <= vertices, f"invalid IQM mesh {i}")
        off, = struct.unpack_from("<I",raw,start+i*24)
        end = raw.find(b"\0",text+off)
        require(end >= text+off,f"invalid IQM mesh name {i}")
        names.append(raw[text+off:end].decode())
    for group in doc["morphs"]:
        for item in group.get("geometry_coverage",[]):
            i = item["mesh_index"]
            obj = item["object"]
            require(type(i) is int and 0 <= i < len(names) and
                    (names[i] == obj or names[i].startswith(obj+"_")),
                    f"{group['name']}: wrong mesh {i} for {obj}")
    for name,first,count,_ in clip_table(raw):
        require(first+count <= frames, f"{name}: frames outside IQM")


def identity(member):
    pair = member["object"], member["key"]
    require(all(isinstance(x, str) and x.strip() for x in pair), f"invalid member {pair}")
    return pair


def source_context(doc, args, version):
    asset = doc.get("source") or getattr(args, "json_path", None) or getattr(args, "data_name", "<morphs>")
    pieces = [f"version {version}", f"asset {asset}"]
    iqm = getattr(args, "iqm_path", None)
    if iqm is not None:
        pieces.append(f"IQM {iqm}")
    binary = getattr(args, "data_path", None) or getattr(args, "data_name", None)
    if binary is not None:
        pieces.append(f"binary {binary}")
    return ", ".join(pieces)


def convert_animated(doc, raw, data, meshes, vertices, args):
    context = source_context(doc, args, 2)
    iqm_label = getattr(args, "iqm_path", None) or getattr(args, "data_name", "<IQM>")
    data_label = getattr(args, "data_path", None) or getattr(args, "data_name", "<binary>")

    def need(ok, reason):
        if not ok:
            raise ConversionError(f"{context}: {reason}")

    need(isinstance(doc.get("iqm_sha256"), str) and doc.get("iqm_sha256") and
         isinstance(doc.get("data_sha256"), str) and doc.get("data_sha256"),
         "missing IQM or morph binary identity")
    need(doc["iqm_sha256"] == hashlib.sha256(raw).hexdigest(),
         f"stale IQM identity for {iqm_label}")
    need(doc["data_sha256"] == hashlib.sha256(data).hexdigest(),
         f"stale morph binary identity for {data_label}")
    need(type(doc.get("vertex_count")) is int and vertices == doc["vertex_count"]
         and vertices > 0 and len(data) % 4 == 0, "invalid size")
    clips = clip_table(raw)
    need(bool(clips) and len(clips) == len(doc.get("clips", [])), "clip count mismatch")
    blocks = []

    def read(offset, length, label):
        need(type(offset) is int and 0 <= offset and length > 0 and
             (offset + length)*4 <= len(data), f"{label}: invalid range")
        blocks.append((offset, offset + length))
        return struct.unpack_from(f"<{length}f", data, offset*4)

    need(isinstance(doc.get("morphs"), list), "missing morph list")
    need(isinstance(doc.get("required_members"), list), "missing required members")
    need(isinstance(doc.get("clips"), list), "missing clips")
    required = list(map(identity, doc["required_members"]))
    auto, manual, all_manual, empty_manual = [], [], [], []
    names, members, representatives = set(), set(), {}
    listing = []
    for morph in doc["morphs"]:
        name = morph.get("name")
        need(isinstance(name, str) and name.strip() and name not in names,
             f"duplicate or empty control {name}")
        names.add(name)
        group = list(map(identity, morph["members"]))
        need(group and group == sorted(set(group)) and not members.intersection(group),
             f"{name}: duplicate or unordered members")
        members.update(group)
        automatic = morph.get("owner") == "Clip"
        expected = {}
        if automatic:
            auto.append(name)
            representatives[name] = group
            for entry in morph["geometry_coverage"]:
                i = entry["mesh_index"]
                need(type(i) is int and type(entry["vertex_count"]) is int and i not in expected,
                     f"{name}: invalid or duplicate coverage")
                expected[i] = entry
            need({entry["object"] for entry in expected.values()} == {o for o, _ in group},
                 f"{name}: missing object coverage")
        else:
            need(morph.get("owner") == "Manual" and len(group) == 1,
                 f"{name}: invalid ownership")
            all_manual.append(name)
        ranges = []
        nonzero = False
        for target in morph["targets"]:
            i, count = target.get("mesh_index"), target.get("vertex_count")
            need(type(i) is int and 0 <= i < len(meshes) and type(count) is int
                 and count == meshes[i][1] and count > 0, f"{name}: bad mesh {i}")
            first = meshes[i][0]
            need(first + count <= vertices and all(first >= b or first+count <= a for a,b in ranges),
                 f"{name}: overlapping or invalid mesh {i}")
            ranges.append((first, first + count))
            if automatic:
                evidence = expected.pop(i, None)
                need(evidence and (evidence["object"], evidence["vertex_count"]) == (target["object"], count),
                     f"{name}: misdirected mesh {i}")
            label = f"{name} {target.get('object','')} mesh {i}"
            normals = target.get("has_normal_deltas")
            need(type(normals) is bool and type(target.get("normal_offset_f32",0)) is int,
                 f"{label}: invalid normal metadata")
            if automatic:
                need(normals == ("normal_sha256" in evidence), f"{label}: normal coverage mismatch")
            values = ()
            for channel in (("position","normal") if normals else ("position",)):
                offset = target.get(channel+"_offset_f32")
                need(type(offset) is int, f"{label}: invalid {channel} offset")
                values += read(offset, count*3, label)
                if automatic:
                    payload = memoryview(data)[offset*4:offset*4+count*12]
                    need(hashlib.sha256(payload).hexdigest() == evidence.get(channel+"_sha256"),
                         f"{label}: {channel} payload mismatch or missing evidence, re-export the asset")
            need(all(map(math.isfinite, values)), f"{label}: nonfinite data")
            if automatic:
                need(any(values), f"{name}: empty or invalid target {i}")
            else:
                nonzero = nonzero or any(values)
        need(not expected, f"{name}: missing meshes {expected}")
        if automatic:
            pass
        elif nonzero:
            manual.append(name)
        else:
            empty_manual.append(name)
        listing.append((morph.get("owner"), name, group,
                        not ranges or (not automatic and not nonzero)))
    need(sorted(required) == sorted(x for g in representatives.values() for x in g),
         "incomplete automatic inventory")
    need(len(auto) <= MAX_MORPHS,
         f"automatic controls exceed capacity: {len(auto)} required, "
         f"{MAX_MORPHS} allowed: {', '.join(auto)}")
    need(auto == sorted(auto, key=representatives.get), "invalid automatic ordering")
    required_count = len(auto)
    explicit = choose_morphs(all_manual, args.morphs) if args.morphs is not None else None
    selected_usable, skipped_selected = select_manual(
        all_manual, empty_manual, explicit, args.automatic_only)
    selected = len(selected_usable)
    remaining = MAX_MORPHS - required_count - selected
    excess = max(0, required_count + selected - MAX_MORPHS)
    if args.list_morphs:
        for owner, name, group, is_empty in listing:
            print(owner, name, group, "(empty)" if is_empty else "")
        report_counts(required_count, selected, empty_manual, remaining, excess)
        return None
    report_counts(required_count, selected, skipped_selected, remaining, excess)
    if excess:
        raise ConversionError(
            f"{context}: {required_count} required + {selected} selected manual controls exceed "
            f"{MAX_MORPHS} (remaining {remaining}, excess {excess}): {', '.join(selected_usable)}")
    geometry, entry_base, _ = pack_sparse_geometry(doc, data, meshes, vertices, auto+selected_usable)
    clip_samples = []
    for i, (name, first, count, fps) in enumerate(clips):
        clip = doc["clips"][i]
        need(all(type(clip[k]) is int for k in ("index","first_frame","frame_count"))
             and type(clip["fps"]) in (int,float), f"{name}: invalid clip field type")
        need((i,name,first,count,fps) == tuple(clip[k] for k in
                ("index","name","first_frame","frame_count","fps")), f"{name}: stale clip metadata")
        tracks = {}
        for track in clip["tracks"]:
            key = identity(track["member"])
            need(type(track["count"]) is int and key not in tracks and track["count"] == count,
                 f"{name}: bad track {key}")
            samples = read(track["offset_f32"],count,f"{name} {key}")
            need(all(0 <= w <= 1 for w in samples), f"{name}: invalid weights {key}")
            tracks[key] = samples
        need(sorted(tracks) == sorted(required), f"{name}: missing tracks")
        block = []
        for frame in range(count):
            for control, group in representatives.items():
                values = [tracks[k][frame] for k in group]
                need(max(values)-min(values) <= .0001, f"{name}: divergent {control} at {frame}")
                block.append(values[0])
        clip_samples.append(block)
    end = 0
    for start,limit in sorted(blocks):
        need(start == end, "binary overlap or gap")
        end = limit
    need(end*4 == len(data), "unclaimed data")
    return {
        "vertex_count": vertices,
        "names": auto + selected_usable,
        "automatic_count": len(auto),
        "geometry": geometry,
        "entry_base": entry_base,
        "frame_counts": [count for _, _, count, _ in clips],
        "clip_samples": clip_samples,
    }


def find_extension_payloads(iqm_bytes: bytes) -> list[tuple[int, int]]:
    """Return (data offset, data length) for every SUGM extension node."""
    require(len(iqm_bytes) >= 124 and iqm_bytes[:16] == IQM_MAGIC, "not an IQM file")
    require(struct.unpack_from("<I", iqm_bytes, 16)[0] == IQM_VERSION,
            "unsupported IQM version")
    require(struct.unpack_from("<I", iqm_bytes, IQM_HEADER_FILESIZE)[0] == len(iqm_bytes),
            "IQM size mismatch")
    num_ext, ofs_ext = struct.unpack_from("<II", iqm_bytes, IQM_HEADER_EXTENSIONS)
    node = ofs_ext
    found: list[tuple[int, int]] = []
    seen: set[int] = set()
    if num_ext == 0:
        require(ofs_ext == 0, "invalid IQM extension table")
    for _ in range(num_ext):
        require(node != 0 and node + EXT_NODE.size <= len(iqm_bytes),
                "invalid IQM extension node")
        require(node not in seen, "cyclic IQM extension list")
        seen.add(node)
        name = bytes(iqm_bytes[node : node + 4])
        num_data, ofs_data, next_ofs = struct.unpack_from("<III", iqm_bytes, node + 4)
        require(ofs_data + num_data <= len(iqm_bytes), "invalid IQM extension data")
        require(ofs_data % 16 == 0, "misaligned IQM extension data")
        if name == PAYLOAD_MAGIC:
            found.append((ofs_data, num_data))
        node = next_ofs
    require(node == 0, "invalid IQM extension list")
    return found


def validate_sugm_payload(raw: bytes, offset: int, length: int) -> None:
    """Independently check the written SUGM payload's structural layout."""
    require(length >= SUGM_HEADER.size, "truncated SUGM payload")
    (magic, version, byte_length, vertex_count, morph_count, automatic_count,
     name_offsets_offset, names_offset, names_length, clip_count, clips_offset,
     geometry_offset, geometry_length, entry_base, samples_offset, samples_count) = \
        SUGM_HEADER.unpack_from(raw, offset)
    require(magic == PAYLOAD_MAGIC and version == PAYLOAD_VERSION and byte_length == length,
            "invalid SUGM payload header")
    iqm_vertices, = struct.unpack_from("<I", raw, IQM_HEADER_VERTEXES)
    iqm_anims, = struct.unpack_from("<I", raw, 84)
    require(vertex_count == iqm_vertices and morph_count <= MAX_MORPHS and
            automatic_count <= morph_count and clip_count == iqm_anims,
            "SUGM payload count mismatch")
    sections = [
        (name_offsets_offset, morph_count * 4, 4),
        (names_offset, names_length, 4),
        (clips_offset, clip_count * 8, 4),
        (geometry_offset, geometry_length, 16),
        (samples_offset, samples_count * 4, 16),
    ]
    occupied = []
    for start, count, alignment in sections:
        require(start >= 64 and count >= 0 and start + count <= length and
                start % alignment == 0,
                "SUGM payload section outside bounds or misaligned")
        if count > 0:
            occupied.append((start, start + count))
    occupied.sort()
    end = 0
    for start, limit in occupied:
        require(start >= end, "SUGM payload sections overlap")
        end = limit
    require(entry_base == align_up(vertex_count + 1, 4) and geometry_length >= entry_base * 4 and
            (geometry_length - entry_base * 4) % 32 == 0, "SUGM geometry layout mismatch")
    pair_count, = struct.unpack_from("<I", raw, offset + geometry_offset + vertex_count * 4)
    require(entry_base * 4 + pair_count * 32 == geometry_length, "SUGM geometry length mismatch")
    clips = clip_table(raw)
    require(len(clips) == clip_count, "SUGM clip count mismatch")
    running = samples_offset
    for i, (_, _, frames, _) in enumerate(clips):
        sample_offset, sample_count = struct.unpack_from("<II", raw, offset + clips_offset + i * 8)
        require(sample_offset % 4 == 0, "SUGM clip sample offset misaligned")
        require(sample_count == automatic_count * frames, "SUGM clip sample count mismatch")
        if automatic_count == 0:
            require(sample_offset == samples_offset, "SUGM zero-sample offset mismatch")
        else:
            require(sample_offset == running, "SUGM clip sample offset mismatch")
            running += sample_count * 4
    if automatic_count == 0:
        require(samples_count == 0, "SUGM zero automatic count with samples")
    else:
        require(running == samples_offset + samples_count * 4, "SUGM sample block coverage mismatch")


def verify_staged_iqm(path: Path, expected_payload: bytes | None) -> None:
    raw = path.read_bytes()
    found = find_extension_payloads(raw)
    if expected_payload is None:
        require(not found, f"unexpected SUGM extension in {path}")
        return
    require(len(found) == 1, f"{path}: expected one SUGM extension")
    offset, length = found[0]
    require(offset % 16 == 0, f"{path}: misaligned SUGM payload")
    require(length >= SUGM_HEADER.size, f"{path}: truncated SUGM payload")
    magic, version, byte_length = struct.unpack_from("<4sII", raw, offset)
    require(magic == PAYLOAD_MAGIC and version == PAYLOAD_VERSION and
            byte_length == length, f"{path}: invalid SUGM payload header")
    require(raw[offset : offset + length] == expected_payload,
            f"{path}: staged SUGM payload mismatch")
    try:
        validate_sugm_payload(raw, offset, length)
    except ConversionError as exc:
        raise ConversionError(f"{path}: {exc}") from exc


def publish(outputs, force, verify=None, allow_existing=False):
    require(len({p.resolve() for p,_ in outputs}) == len(outputs), "duplicate output paths")
    previous = {}
    with contextlib.ExitStack() as stack:
        staged = {}
        for path, payload in outputs:
            require(force or allow_existing or not path.exists(), f"{path} exists, pass --force")
            path.parent.mkdir(parents=True,exist_ok=True)
            tmp = Path(stack.enter_context(tempfile.TemporaryDirectory(dir=path.parent))) / path.name
            tmp.write_bytes(payload)
            require(tmp.read_bytes() == payload, f"failed verification: {path}")
            staged[path] = tmp
        if verify:
            verify(staged)
        try:
            for path,tmp in staged.items():
                previous[path] = path.read_bytes() if path.exists() else None
                os.replace(tmp,path)
        except BaseException:
            for path,old in previous.items():
                if old is None:
                    path.unlink(missing_ok=True)
                else:
                    path.write_bytes(old)
            raise


def _prepare_output(args, iqm_path: Path, json_path: Path, source_bin: Path) -> Path:
    out_path = Path(args.out) if args.out else iqm_path
    require(out_path.resolve() not in (json_path.resolve(), source_bin.resolve()),
            "output IQM must be distinct from the morph JSON and binary inputs")
    if out_path.resolve() != iqm_path.resolve() and out_path.exists() and not args.force:
        raise ConversionError(f"{out_path} exists, pass --force to overwrite")
    return out_path


def _publish_iqm(out_path: Path, iqm_path: Path, base: bytes, result, args) -> None:
    if result["names"]:
        payload = build_payload(result["vertex_count"], result)
        output = append_iqm_extension(base, payload)
    else:
        payload = None
        output = base
    publish(
        [(out_path, output)],
        args.force,
        lambda paths: verify_staged_iqm(paths[out_path], payload),
        allow_existing=out_path.resolve() == iqm_path.resolve(),
    )


def main() -> int:
    args = parse_args()
    json_path = Path(args.morphs_json)
    iqm_path = Path(args.iqm)
    version = None
    companion = iqm_path

    try:
        doc = load_json(json_path)
        require(type(doc.get("version")) is int, "invalid version")
        version = doc["version"]
        source_name = doc.get("binary", "morphs.bin")
        require(isinstance(source_name, str) and source_name, "invalid binary path")
        companion = json_path.parent / source_name
        if version == 2:
            source = companion
            if source.resolve() == iqm_path.resolve():
                raise ConversionError("morph binary must differ from the IQM input")
            args.data_name = source.name
            args.json_path = json_path
            args.iqm_path = iqm_path
            args.data_path = source
            raw = iqm_path.read_bytes()
            vertices, meshes = read_iqm_meshes(iqm_path)
            data = source.read_bytes()
            validate_tables(raw, doc, meshes, vertices)
            result = convert_animated(doc, raw, data, meshes, vertices, args)
            if result is None:
                return 0
            out_path = _prepare_output(args, iqm_path, json_path, source)
            _publish_iqm(out_path, iqm_path, raw, result, args)
            print("wrote", out_path)
            return 0

        require(version == 1, "expected v1 or animated v2 input")
        validate_legacy(doc)
        source_bin_path = companion
        args.data_name = source_bin_path.name
        args.json_path = json_path
        args.iqm_path = iqm_path
        args.data_path = source_bin_path
        try:
            data = source_bin_path.read_bytes()
        except FileNotFoundError as exc:
            raise ConversionError(f"morph data not found: {source_bin_path}") from exc
        if len(data) % 4 != 0:
            raise ConversionError(
                "%s is not a whole number of float32 values" % source_bin_path
            )
        raw = iqm_path.read_bytes()
        num_vertexes, meshes = read_iqm_meshes(iqm_path)
        validate_tables(raw, doc, meshes, num_vertexes)
        clips = clip_table(raw)
        frame_counts = [count for _, _, count, _ in clips]
        source_text = f"asset {json_path}, IQM {iqm_path}, binary {source_bin_path}"
        names, empty = inspect_source(doc, data, meshes, num_vertexes, 1, source_text)
        explicit = choose_morphs(names, args.morphs) if args.morphs is not None else None
        usable, skipped = select_manual(names, empty, explicit, args.automatic_only)
        selected = len(usable)
        remaining = MAX_MORPHS - selected
        excess = max(0, selected - MAX_MORPHS)
        if args.list_morphs:
            empty_set = set(empty)
            for name in names:
                print(name + (" (empty)" if name in empty_set else ""))
            report_counts(0, selected, empty, remaining, excess)
            return 0
        report_counts(0, selected, skipped, remaining, excess)
        if excess:
            raise ConversionError(
                f"{source_text}: required 0, selected {selected}, remaining {remaining}, "
                f"excess {excess}; {selected} manual controls exceed {MAX_MORPHS}: "
                f"{', '.join(usable)}")
        result = convert(doc, data, meshes, num_vertexes, usable, frame_counts)
        out_path = _prepare_output(args, iqm_path, json_path, source_bin_path)
        _publish_iqm(out_path, iqm_path, raw, result, args)
        print("wrote", out_path)
        return 0
    except (ConversionError, OSError, KeyError, IndexError, TypeError, ValueError, AttributeError, struct.error) as exc:
        print(f"morphs_to_sugoi: {json_path} (version {version}, IQM {iqm_path}, "
              f"companion {companion}): {exc}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    raise SystemExit(main())
