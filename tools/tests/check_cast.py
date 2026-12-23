import csv
from pathlib import Path

def reference(path):
    counts = dict(Akane=4, Rei=2, Mari=1, Natsuki=2)
    expected = {(actor, action, i) for actor in counts
                for action, length in [('Idle',97),('SitIdle',97),('SitDown',72),('StandUp',72)]
                for i in range(length)}
    result = {}
    with Path(path).open() as f:
        for actor, action, src, local, value, members, spread in list(csv.reader(f))[1:]:
            key = actor, action, int(local)
            assert key in expected and key not in result and int(src)==int(local)+1, key
            assert int(members)==counts[actor] and 0<=float(spread)<=.0001 and 0<=float(value)<=1, key
            result[key]=float(value)
    assert result.keys()==expected
    return result


def prime(text):
    import re, json
    stack = [[]]
    for token in re.findall(r'"(?:[^"\\]|\\.)*"|\[|\]|[^\s\[\]"]+', text):
        if token == '[':
            stack.append([])
        elif token == ']':
            item = stack.pop()
            stack[-1].append(item)
        else:
            stack[-1].append(json.loads(token) if token[0] in '"-0123456789' or token in ('true','false') else token)
    assert len(stack)==1 and len(stack[0])==1
    return dict(stack[0][0])


def check(root, actor, rows):
    import struct, hashlib, json
    directory = root/actor
    raw = (directory/(actor+'.iqm')).read_bytes()
    source = json.loads((directory/'morphs.json').read_text())
    data = (directory/source['binary']).read_bytes()
    doc = prime((directory/(actor.lower()+'.morphs')).read_text())
    final = (directory/doc['Data']).read_bytes()
    sha = lambda b: hashlib.sha256(b).hexdigest()
    assert sha(raw)==source['iqm_sha256']==doc['IqmSha256']
    assert sha(data)==source['data_sha256'] and sha(final)==doc['DataSha256']
    assert doc['AutomaticCount']==1
    expected = {
        'Akane': [('Body','Akane seated skirt')]+[('Akane | '+n,'Seated waistcoat') for n in
                                                  ['Gold edging','Waistcoat','Waistcoat buttons']],
        'Rei': [('Body','Seated drape'),('Body','Seated skirt clearance')],
        'Mari': [('Body','Seated drape')],
        'Natsuki': [('Body','Seated drape'),('Natsuki | Waist jacket','Seated drape')]}
    identity = lambda p:(p['object'],p['key'])
    group, = [g for g in source['morphs'] if g['owner']=='Clip']
    members = sorted(expected[actor])
    assert list(map(identity,group['members']))==members,group['members']
    assert sorted(map(identity,source['required_members']))==members
    control = dict(doc['Morphs'][0])
    assert control['Name']==group['name']
    coverage = group['geometry_coverage']
    assert {m['object'] for m in coverage}=={o for o,k in members}
    assert len(coverage)==len(group['targets'])==len(control['Targets'])
    n,start = struct.unpack_from('<II',raw,36)
    for m in coverage:
        i = m['mesh_index']
        assert 0<=i<n
        first,num = struct.unpack_from('<II',raw,start+24*i+8)
        target, = [t for t in group['targets'] if t['mesh_index']==i]
        out, = [dict(t) for t in control['Targets'] if dict(t)['FirstVertex']==first]
        assert target['object']==m['object'] and num==m['vertex_count']==target['vertex_count']==out['VertexCount']
        assert target['has_normal_deltas']==out['HasNormalDeltas']
        for channel in (['Position','Normal'] if out['HasNormalDeltas'] else ['Position']):
            a,b = 4*target[channel.lower()+'_offset_f32'],4*out[channel+'Offset']
            assert data[a:a+12*num]==final[b:b+12*num] and len(final[b:b+12*num])==12*num,m
    count,offset = struct.unpack_from('<II',raw,84)
    text, = struct.unpack_from('<I',raw,32)
    assert count==len(doc['Clips'])==len(source['clips'])==4
    seen = set()
    worst = 0
    for i,clip in enumerate(source['clips']):
        out = dict(doc['Clips'][i])
        off,first,num,fps = struct.unpack_from('<IIIf',raw,offset+20*i)
        name = raw[text+off:].split(b'\0',1)[0].decode()
        assert name.startswith(actor+' | ')
        assert (i,name,first,num,fps)==tuple(clip[k] for k in ['index','name','first_frame','frame_count','fps'])
        assert (i,name,first,num,fps)==tuple(out[k] for k in ['Index','Name','FirstFrame','FrameCount','Fps'])
        assert sorted(identity(t['member']) for t in clip['tracks'])==members
        assert out['SampleCount']==num
        for local in range(num):
            key = actor,name[len(actor)+3:],local
            assert key not in seen
            seen.add(key)
            sample, = struct.unpack_from('<f',final,4*(out['SampleOffset']+local))
            for track in clip['tracks']:
                assert track['count']==num
                v, = struct.unpack_from('<f',data,4*(track['offset_f32']+local))
                if identity(track['member'])==members[0]:
                    assert sample==v,key
                err = abs(v-rows[key])
                assert err<=.0001,(key,track['member'],v,rows[key])
                worst = max(worst,err)
    assert len(seen)==338
    print(actor,len(seen),'maximum error',worst)


if __name__=='__main__':
    import argparse
    parser = argparse.ArgumentParser()
    parser.add_argument('root',type=Path)
    parser.add_argument('csv',type=Path)
    parser.add_argument('--character')
    args = parser.parse_args()
    rows = reference(args.csv)
    for name in ([args.character] if args.character else ['Akane','Rei','Mari','Natsuki']):
        check(args.root,name,rows)
