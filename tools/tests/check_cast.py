import csv
import json
import math
import struct
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from test_embedded_iqm import parse_embedded


def reference(path):
    counts = dict(Akane=4, Rei=2, Mari=1, Natsuki=2)
    expected = {(actor, action, i) for actor in counts
                for action, length in [('Idle', 97), ('SitIdle', 97), ('SitDown', 72), ('StandUp', 72)]
                for i in range(length)}
    result = {}
    with Path(path).open() as f:
        for actor, action, src, local, value, members, spread in list(csv.reader(f))[1:]:
            key = actor, action, int(local)
            assert key in expected and key not in result and int(src) == int(local) + 1, key
            assert int(members) == counts[actor] and 0 <= float(spread) <= .0001 and 0 <= float(value) <= 1, key
            result[key] = float(value)
    assert result.keys() == expected
    return result


def iqm_clips(raw):
    count, start = struct.unpack_from('<II', raw, 84)
    size, text = struct.unpack_from('<II', raw, 28)
    clips = []
    for i in range(count):
        off, first, frames, fps, _ = struct.unpack_from('<IIIfI', raw, start + 20 * i)
        end = raw.find(b'\0', text + off)
        assert end >= text + off
        clips.append((raw[text + off:end].decode(), first, frames, fps))
    return clips


def iqm_meshes(raw):
    count, start = struct.unpack_from('<II', raw, 36)
    return [struct.unpack_from('<II', raw, start + 24 * i + 8) for i in range(count)]


EXPECTED_MEMBERS = {
    'Akane': [('Body', 'Akane seated skirt')] + [('Akane | ' + n, 'Seated waistcoat') for n in
                                                  ['Gold edging', 'Waistcoat', 'Waistcoat buttons']],
    'Rei': [('Body', 'Seated drape'), ('Body', 'Seated skirt clearance')],
    'Mari': [('Body', 'Seated drape')],
    'Natsuki': [('Body', 'Seated drape'), ('Natsuki | Waist jacket', 'Seated drape')],
}


def check(root, actor, rows):
    directory = root / actor
    raw = (directory / (actor + '.iqm')).read_bytes()
    for sidecar in (actor.lower() + '.morphs', actor.lower() + '.morphs.bin'):
        assert not (directory / sidecar).exists(), f'{actor}: legacy sidecar {sidecar} still present'
    parsed = parse_embedded(raw)
    assert parsed['automatic_count'] == 1, parsed['automatic_count']
    assert parsed['names'] and all(name.strip() for name in parsed['names'])
    assert len(set(parsed['names'])) == len(parsed['names'])
    members = sorted(EXPECTED_MEMBERS[actor])
    clips = iqm_clips(raw)
    assert len(clips) == len(parsed['clips']) == 4, clips
    source_path = directory / 'morphs.json'
    if source_path.exists():
        source = json.loads(source_path.read_text())
        data = (directory / source['binary']).read_bytes()
        group, = [g for g in source['morphs'] if g['owner'] == 'Clip']
        identity = lambda p: (p['object'], p['key'])
        assert group['name'] == parsed['names'][0]
        assert list(map(identity, group['members'])) == members, group['members']
        assert sorted(map(identity, source['required_members'])) == members
        coverage = group['geometry_coverage']
        assert {m['object'] for m in coverage} == {o for o, _ in members}
        assert len(coverage) == len(group['targets'])
        meshes = iqm_meshes(raw)
        control = parsed['names'].index(group['name'])
        expected_records = {}
        for target in group['targets']:
            first, count = meshes[target['mesh_index']]
            assert count == target['vertex_count']
            has_normal = target['has_normal_deltas']
            for v in range(count):
                pos = struct.unpack_from('<3f', data, (target['position_offset_f32'] + v * 3) * 4)
                if has_normal:
                    normal = struct.unpack_from('<3f', data, (target['normal_offset_f32'] + v * 3) * 4)
                else:
                    normal = (0.0, 0.0, 0.0)
                if any(pos) or any(normal):
                    expected_records[(first + v, control)] = (pos, normal)
        actual_records = {(v, c): (p, n) for v, c, p, n in parsed['records'] if c == control}
        assert actual_records == expected_records, (len(actual_records), len(expected_records))
        assert len(source['clips']) == len(clips)
        for i, (meta, iqm_clip) in enumerate(zip(source['clips'], clips)):
            name, first, frames, fps = iqm_clip
            assert (meta['index'], meta['name'], meta['first_frame'], meta['frame_count'], float(meta['fps'])) == \
                   (i, name, first, frames, float(fps))
            offset, count = parsed['clips'][i]
            assert count == frames
            base = (offset - parsed['samples_offset']) // 4
            for track in meta['tracks']:
                assert track['count'] == frames
                for local in range(frames):
                    v = struct.unpack_from('<f', data, 4 * (track['offset_f32'] + local))[0]
                    assert math.isfinite(v) and 0 <= v <= 1
                    assert abs(parsed['samples'][base + local] - v) <= .0001, (actor, name, local, track['member'])
    seen = set()
    worst = 0
    for i, (name, first, frames, fps) in enumerate(clips):
        assert name.startswith(actor + ' | ')
        offset, count = parsed['clips'][i]
        assert count == frames * parsed['automatic_count']
        base = (offset - parsed['samples_offset']) // 4
        for local in range(frames):
            key = (actor, name[len(actor) + 3:], local)
            assert key not in seen
            seen.add(key)
            sample = parsed['samples'][base + local]
            err = abs(sample - rows[key])
            assert err <= .0001, (key, sample, rows[key])
            worst = max(worst, err)
    assert len(seen) == 338, len(seen)
    print(actor, len(seen), 'maximum error', worst)


if __name__ == '__main__':
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument('root', type=Path)
    parser.add_argument('csv', type=Path)
    parser.add_argument('--character')
    args = parser.parse_args()
    rows = reference(args.csv)
    for name in ([args.character] if args.character else ['Akane', 'Rei', 'Mari', 'Natsuki']):
        check(args.root, name, rows)
