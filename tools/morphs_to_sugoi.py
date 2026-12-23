#!/usr/bin/env python3
"""Convert odin-style morph sidecars to Sugoi's morph sidecar format.

`iqm_export_with_morphs.py` (and `extract_gltf_morphs.py`) emit:

    morphs.json   metadata, with targets addressed by IQM mesh index
    morphs.bin    little-endian float32 position/normal deltas

Sugoi reads a Prime s-expression manifest plus a packed float32 data file:

    <name>.morphs       [Version 1] [Data "<name>.morphs.bin"] [Morphs ...]
    <name>.morphs.bin   little-endian float32 deltas

The difference is the addressing. Sugoi targets the actor's combined vertex
buffer with absolute `FirstVertex` ranges and sequential data offsets; the
exporter targets per-mesh ranges and leaves the source offsets sparse. This
script maps each target through its IQM mesh's `first_vertex`, repacks every
target's deltas sequentially, and writes the manifest.

Version 2 also contains frame-major samples after the deltas. Automatic
controls occupy the first slots. Pass --morphs to order manual controls
or --automatic-only to keep corrections alone. The combined limit is eight.

Examples:

    # See what the exporter produced
    python3 tools/morphs_to_sugoi.py assets/actors/Akane/morphs.json \
        assets/actors/Akane/Akane.iqm --list-morphs

    # Convert eight chosen morphs, in the order they should appear
    python3 tools/morphs_to_sugoi.py assets/actors/Akane/morphs.json \
        assets/actors/Akane/Akane.iqm \
        --morphs Fcl_ALL_Neutral,Fcl_ALL_Joy,Fcl_ALL_Angry,Fcl_ALL_Sorrow,Fcl_ALL_Surprised,Fcl_ALL_Fun,Fcl_EYE_Close,Fcl_MTH_A \
        -o assets/actors/Akane/akane.morphs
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
MAX_MORPHS = 8

IQM_MAGIC = b"INTERQUAKEMODEL\x00"
IQM_VERSION = 2
IQM_HEADER_MESHES = 36          # num_meshes
IQM_HEADER_MESH_OFFSET = 40     # ofs_meshes
IQM_HEADER_VERTEXES = 48        # num_vertexes
IQM_MESH_STRUCT = struct.Struct("<6I")
IQM_MESH_FIRST_VERTEX = 2       # field index within the mesh struct
IQM_MESH_NUM_VERTEXES = 3


class ConversionError(RuntimeError):
    pass


def parse_args() -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Convert morphs.json/morphs.bin to Sugoi's .morphs sidecars."
    )
    parser.add_argument("morphs_json", help="Path to the exporter's morphs.json")
    parser.add_argument("iqm", help="The IQM exported with that morphs.json")
    parser.add_argument(
        "-o",
        "--out",
        help="Output manifest (default: <iqm stem>.morphs beside the IQM)",
    )
    parser.add_argument(
        "--bin-out",
        help="Output delta file (default: <manifest>.bin)",
    )
    parser.add_argument(
        "--morphs",
        help=(
            "Comma-separated morph names to include, in manifest order. "
            "Required when the JSON holds more than 8."
        ),
    )
    parser.add_argument(
        "--list-morphs",
        action="store_true",
        help="List the morph names in the JSON and exit",
    )
    parser.add_argument(
        "--force",
        action="store_true",
        help="Overwrite existing output files",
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
        chosen = available
    else:
        chosen = [name.strip() for name in requested.split(",") if name.strip()]
        if not chosen:
            raise ConversionError("--morphs named no morphs")
        missing = [name for name in chosen if name not in available]
        if missing:
            raise ConversionError(
                "unknown morph(s): %s\navailable:\n  %s"
                % (", ".join(missing), "\n  ".join(available))
            )
        if len(set(chosen)) != len(chosen):
            raise ConversionError("--morphs names a morph more than once")

    if len(chosen) == 0:
        raise ConversionError("the morphs JSON contains no morphs")
    if len(chosen) > MAX_MORPHS:
        raise ConversionError(
            "%d morphs selected but Sugoi supports at most %d; "
            "choose up to %d with --morphs (see --list-morphs)"
            % (len(chosen), MAX_MORPHS, MAX_MORPHS)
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
            any(m.get("owner") == "Clip" for m in doc.get("morphs", []))):
        raise ConversionError("v1 cannot contain animated controls or tracks. Re-export as v2.")


def convert(doc, data, meshes, num_vertexes, chosen):
    validate_legacy(doc)
    return pack_geometry(doc, data, meshes, num_vertexes, chosen)


def pack_geometry(
    doc: dict[str, Any],
    data: bytes,
    meshes: list[tuple[int, int]],
    num_vertexes: int,
    chosen: list[str],
) -> tuple[list[float], str, int, int]:
    """Return (packed floats, manifest body, morph count, target count)."""
    by_name = {morph["name"]: morph for morph in doc.get("morphs", [])}
    packed: list[float] = []
    morph_records: list[str] = []
    target_count = 0

    for name in chosen:
        morph = by_name[name]
        target_records: list[str] = []
        for target in morph.get("targets", []):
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

            position_offset = len(packed)
            packed.extend(
                read_deltas(
                    data,
                    target["position_offset_f32"],
                    vertex_count,
                    "morph '%s' position" % name,
                )
            )

            normal_offset = 0
            if target["has_normal_deltas"]:
                normal_offset = len(packed)
                packed.extend(
                    read_deltas(
                        data,
                        target["normal_offset_f32"],
                        vertex_count,
                        "morph '%s' normal" % name,
                    )
                )

            target_records.append(
                "[[FirstVertex %d] [VertexCount %d] [HasNormalDeltas %s] "
                "[PositionOffset %d] [NormalOffset %d]]"
                % (
                    first_vertex,
                    vertex_count,
                    "true" if target["has_normal_deltas"] else "false",
                    position_offset,
                    normal_offset,
                )
            )
            target_count += 1

        if not target_records:
            raise ConversionError("morph '%s' has no targets" % name)

        morph_records.append(
            "[[Name %s] [Targets [%s]]]"
            % (json.dumps(name,ensure_ascii=False), " ".join(target_records))
        )

    return packed, " ".join(morph_records), len(chosen), target_count


def write_outputs(
    manifest_path: Path,
    bin_path: Path,
    packed: list[float],
    morphs_body: str,
    force: bool,
) -> None:
    for output in (manifest_path, bin_path):
        if output.exists() and not force:
            raise ConversionError(
                "%s already exists; pass --force to overwrite" % output
            )

    manifest_path.parent.mkdir(parents=True, exist_ok=True)
    bin_path.parent.mkdir(parents=True, exist_ok=True)

    try:
        data_name = os.path.relpath(bin_path, manifest_path.parent)
    except ValueError:
        data_name = bin_path.name
    data_name = data_name.replace(os.sep, "/")

    manifest = '[[Version 1] [Data %s] [Morphs [%s]]]\n' % (
        json.dumps(data_name),
        morphs_body,
    )
    binary = struct.pack(f"<{len(packed)}f", *packed)
    publish([(bin_path,binary),(manifest_path,manifest.encode())],force)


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
        end = raw.find(b"\0", text + off, text + size)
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
        end = raw.find(b"\0",text+off,text+size)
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


def convert_animated(doc, raw, data, meshes, vertices, args):
    require(doc["iqm_sha256"] == hashlib.sha256(raw).hexdigest() and
            doc["data_sha256"] == hashlib.sha256(data).hexdigest(), "stale IQM or morph binary")
    require(type(doc["vertex_count"]) is int and vertices == doc["vertex_count"] and vertices > 0 and len(data) % 4 == 0, "invalid size")
    clips = clip_table(raw)
    require(clips and len(clips) == len(doc["clips"]), "clip count mismatch")
    blocks = []

    def read(offset, length, label):
        require(type(offset) is int and 0 <= offset and length > 0 and
                (offset + length)*4 <= len(data), f"{label}: invalid range")
        blocks.append((offset, offset + length))
        return struct.unpack_from(f"<{length}f", data, offset*4)

    required = list(map(identity, doc["required_members"]))
    auto, manual, names, members, representatives = [], [], set(), set(), {}
    for morph in doc["morphs"]:
        name = morph["name"]
        require(name.strip() and name not in names, f"duplicate or empty control {name}")
        names.add(name)
        group = list(map(identity, morph["members"]))
        require(group and group == sorted(set(group)) and not members.intersection(group),
                f"{name}: duplicate or unordered members")
        members.update(group)
        automatic = morph["owner"] == "Clip"
        expected = {}
        if automatic:
            auto.append(name)
            representatives[name] = group
            for entry in morph["geometry_coverage"]:
                i = entry["mesh_index"]
                require(type(i) is int and type(entry["vertex_count"]) is int and i not in expected,
                        f"{name}: invalid or duplicate coverage")
                expected[i] = entry
            require({entry["object"] for entry in expected.values()} == {o for o, _ in group},
                    f"{name}: missing object coverage")
        else:
            require(morph["owner"] == "Manual" and len(group) == 1, f"{name}: invalid ownership")
            if morph["targets"]:
                manual.append(name)
        ranges = []
        for target in morph["targets"]:
            i, count = target["mesh_index"], target["vertex_count"]
            require(type(i) is int and 0 <= i < len(meshes) and type(count) is int
                    and count == meshes[i][1] and count > 0, f"{name}: bad mesh {i}")
            first = meshes[i][0]
            require(first + count <= vertices and all(first >= b or first+count <= a for a,b in ranges),
                    f"{name}: overlapping or invalid mesh {i}")
            ranges.append((first, first + count))
            if automatic:
                evidence = expected.pop(i, None)
                require(evidence and (evidence["object"], evidence["vertex_count"]) == (target["object"], count),
                        f"{name}: misdirected mesh {i}")
            label = f"{name} {target.get('object','')} mesh {i}"
            normals = target["has_normal_deltas"]
            require(type(normals) is bool and type(target.get("normal_offset_f32",0)) is int,
                    f"{label}: invalid normal metadata")
            if automatic:
                require(normals == ("normal_sha256" in evidence), f"{label}: normal coverage mismatch")
            values = ()
            for channel in (("position","normal") if normals else ("position",)):
                offset = target[channel+"_offset_f32"]
                values += read(offset, count*3, label)
                if automatic:
                    payload = memoryview(data)[offset*4:offset*4+count*12]
                    require(hashlib.sha256(payload).hexdigest() == evidence.get(channel+"_sha256"),
                            f"{label}: {channel} payload mismatch or missing evidence, re-export the asset")
            require(any(values) and all(map(math.isfinite,values)), f"{name}: invalid or empty target {i}")
        require(not expected, f"{name}: missing meshes {expected}")
        if args.list_morphs:
            print(morph["owner"], name, group, "" if ranges else "(empty)")
    require(sorted(required) == sorted(x for g in representatives.values() for x in g),
            "incomplete automatic inventory")
    require(0 < len(auto) <= MAX_MORPHS and auto == sorted(auto, key=representatives.get),
            f"invalid automatic ordering or capacity ({len(auto)} of 8)")
    allowance = MAX_MORPHS - len(auto)
    if args.list_morphs:
        print("Remaining manual allowance:", allowance)
    requested = [] if args.automatic_only or args.list_morphs else (
        manual if args.morphs is None else [x.strip() for x in args.morphs.split(",")])
    require(len(requested) <= allowance, f"remaining manual allowance: {allowance}")
    if requested:
        choose_morphs(manual, ",".join(requested))
        require(all(x in manual for x in requested), "invalid manual selection")
    packed, body, _, _ = pack_geometry(doc, data, meshes, vertices, auto+requested)
    records = []
    for i, (name, first, count, fps) in enumerate(clips):
        clip = doc["clips"][i]
        require(all(type(clip[k]) is int for k in ("index","first_frame","frame_count"))
                and type(clip["fps"]) in (int,float), f"{name}: invalid clip field type")
        require((i,name,first,count,fps) == tuple(clip[k] for k in
                ("index","name","first_frame","frame_count","fps")), f"{name}: stale clip metadata")
        tracks = {}
        for track in clip["tracks"]:
            key = identity(track["member"])
            require(type(track["count"]) is int and key not in tracks and track["count"] == count, f"{name}: bad track {key}")
            samples = read(track["offset_f32"],count,f"{name} {key}")
            require(all(0 <= w <= 1 for w in samples), f"{name}: invalid weights {key}")
            tracks[key] = samples
        require(sorted(tracks) == sorted(required), f"{name}: missing tracks")
        offset = len(packed)
        for frame in range(count):
            for control, group in representatives.items():
                values = [tracks[k][frame] for k in group]
                require(max(values)-min(values) <= .0001, f"{name}: divergent {control} at {frame}")
                packed.append(values[0])
        records.append("[[Index %d] [Name %s] [FirstFrame %d] [FrameCount %d] [Fps %s] "
                       "[SampleOffset %d] [SampleCount %d]]" %
                       (i,json.dumps(name,ensure_ascii=False),first,count,fps,offset,len(packed)-offset))
    end = 0
    for start,limit in sorted(blocks):
        require(start == end, "binary overlap or gap")
        end = limit
    require(end*4 == len(data), "unclaimed data")
    binary = struct.pack(f"<{len(packed)}f", *packed)
    return binary, ('[[Version 2] [Data %s] [IqmSha256 "%s"] [DataSha256 "%s"] '
                    '[VertexCount %d] [AutomaticCount %d] [Morphs [%s]] [Clips [%s]]]\n' %
                    (json.dumps(args.data_name),doc["iqm_sha256"],hashlib.sha256(binary).hexdigest(),
                     vertices,len(auto),body," ".join(records)))


def verify_staged(doc, source, meshes, manifest, binary):
    """Read back the serialized ranges independently of the packing cursor."""
    import re
    stack = [[]]
    for token in re.findall(r'"(?:[^"\\]|\\.)*"|\[|\]|[^\s\[\]"]+',manifest.read_text(encoding='utf8')):
        if token == '[':
            stack.append([])
        elif token == ']':
            item = stack.pop()
            stack[-1].append(item)
        else:
            stack[-1].append(json.loads(token) if token.startswith('"') else token)
    require(len(stack)==1 and len(stack[0])==1,"malformed staged manifest")
    final = dict(stack[0][0])
    payload = binary.read_bytes()
    require(hashlib.sha256(payload).hexdigest()==final['DataSha256'] and
            final['IqmSha256']==doc['iqm_sha256'], "stale staged pair")
    automatic = [m for m in doc['morphs'] if m['owner']=='Clip']
    require(int(final['AutomaticCount'])==len(automatic),"wrong automatic prefix")
    for i,group in enumerate(automatic):
        name = group['name']
        dst = dict(final['Morphs'][i])
        require(dst['Name']==name, f"{name}: missing automatic control")
        targets = {int(dict(t)['FirstVertex']):dict(t) for t in dst['Targets']}
        for t in group['targets']:
            first,num = meshes[t['mesh_index']]
            label = f"{name}: {t['object']} mesh {t['mesh_index']}"
            target = targets.pop(first,None)
            require(target and int(target['VertexCount'])==num and
                    target['HasNormalDeltas']==str(t['has_normal_deltas']).lower(), label+" missing or changed")
            for field in (['Position','Normal'] if t['has_normal_deltas'] else ['Position']):
                a = t[field.lower()+'_offset_f32']*4
                b = int(target[field+'Offset'])*4
                require(b>=0 and source[a:a+num*12]==payload[b:b+num*12], label+" "+field)
        require(not targets and len(dst['Targets'])==len(group['targets']),f"{name}: extra targets")
    require(len(final['Clips'])==len(doc['clips']),"missing staged clip")
    for src,record in zip(doc['clips'],final['Clips']):
        clip = dict(record)
        require(clip['Name']==src['name'] and int(clip['SampleCount'])==src['frame_count']*len(automatic),
                f"{src['name']}: invalid sample block")
        tracks = {identity(t['member']):t['offset_f32'] for t in src['tracks']}
        for i,group in enumerate(automatic):
            offset = tracks[identity(group['members'][0])]
            for f in range(src['frame_count']):
                a,b = (offset+f)*4,(int(clip['SampleOffset'])+f*len(automatic)+i)*4
                require(b>=0 and source[a:a+4]==payload[b:b+4], f"{src['name']} frame {f}: sample mismatch")


def publish(outputs, force, verify=None):
    require(len({p.resolve() for p,_ in outputs}) == len(outputs), "duplicate output paths")
    previous = {}
    with contextlib.ExitStack() as stack:
        staged = {}
        for path, payload in outputs:
            require(force or not path.exists(), f"{path} exists, pass --force")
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


def main() -> int:
    args = parse_args()
    json_path = Path(args.morphs_json)
    iqm_path = Path(args.iqm)

    try:
        doc = load_json(json_path)
        require(type(doc.get("version")) is int, "invalid version")
        if doc.get("version") == 2:
            manifest = Path(args.out) if args.out else iqm_path.with_suffix(".morphs")
            binary = Path(args.bin_out or (str(manifest)+".bin"))
            source = json_path.parent / doc["binary"]
            require(len({p.resolve() for p in (manifest,binary,source,iqm_path,json_path)}) == 5,
                    "output paths must be distinct from inputs")
            args.data_name = os.path.relpath(binary,manifest.parent).replace(os.sep,"/")
            vertices, meshes = read_iqm_meshes(iqm_path)
            data = source.read_bytes()
            raw = iqm_path.read_bytes()
            validate_tables(raw,doc,meshes,vertices)
            payload, text = convert_animated(doc,raw,data,meshes,vertices,args)
            if not args.list_morphs:
                publish([(binary,payload),(manifest,text.encode())],args.force,
                        lambda paths: verify_staged(doc,data,meshes,paths[manifest],paths[binary]))
                print("wrote",manifest,binary)
            return 0
        require(doc.get("version") == 1 and not args.automatic_only, "expected v1 or animated v2 input")
        validate_legacy(doc)
        available = [morph["name"] for morph in doc.get("morphs", [])]

        if args.list_morphs:
            for name in available:
                print(name)
            return 0

        chosen = choose_morphs(available, args.morphs)

        manifest_path = (
            Path(args.out)
            if args.out
            else iqm_path.with_suffix(".morphs")
        )
        bin_path = (
            Path(args.bin_out)
            if args.bin_out
            else Path(str(manifest_path) + ".bin")
        )

        source_name = doc.get("binary", "morphs.bin")
        source_bin_path = json_path.parent / source_name
        try:
            data = source_bin_path.read_bytes()
        except FileNotFoundError as exc:
            raise ConversionError(f"morph data not found: {source_bin_path}") from exc
        if len(data) % 4 != 0:
            raise ConversionError(
                "%s is not a whole number of float32 values" % source_bin_path
            )

        num_vertexes, meshes = read_iqm_meshes(iqm_path)
        packed, morphs_body, morph_count, target_count = convert(
            doc, data, meshes, num_vertexes, chosen
        )
        write_outputs(manifest_path, bin_path, packed, morphs_body, args.force)
    except (ConversionError, OSError, KeyError, IndexError, TypeError, ValueError, AttributeError, struct.error) as exc:
        print(f"morphs_to_sugoi: {json_path}: {exc}", file=sys.stderr)
        return 1

    print(
        "wrote %s and %s (%d morph(s), %d target(s), %d floats)"
        % (manifest_path, bin_path, morph_count, target_count, len(packed))
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
