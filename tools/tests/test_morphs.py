import unittest,sys,struct,tempfile,contextlib,io,json
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
import morphs_to_sugoi as m
from check_cast import reference

class MorphTests(unittest.TestCase):
    def test_reference(self):
        data=reference(Path(__file__).resolve().parents[2]/'specs/106-animated-morph-targets/seated-reference.csv')
        self.assertEqual(data['Akane','SitDown',26],.513381)

    def test_clips(self):
        b=bytearray(124)
        struct.pack_into('<II',b,28,9,124)
        struct.pack_into('<II',b,84,2,133)
        b+=b'Idle\0Sit\0'+struct.pack('<IIIfI',0,0,1,24,0)+struct.pack('<IIIfI',5,1,2,24,0)
        self.assertEqual(m.clip_table(b),[('Idle',0,1,24),('Sit',1,2,24)])
        with self.assertRaises(m.ConversionError): m.clip_table(b[:-1])

from types import SimpleNamespace
from hashlib import sha256
from unittest.mock import patch
from check_cast import prime


def fixture():
    raw = bytearray(124)
    struct.pack_into('<II',raw,28,9,124)
    struct.pack_into('<II',raw,84,2,133)
    raw += b'Idle\0Sit\0'+struct.pack('<IIIfI',0,0,1,24,0)+struct.pack('<IIIfI',5,1,2,24,0)
    members = [dict(object=o,key='Fit') for o in ['Body','Buttons','Sleeve']]
    morphs, data, clips = [], [], []
    for i, group in enumerate([members[:2],members[2:],[dict(object='Face',key='Joy')]]):
        morph = dict(name=['Dress','Cuff','Joy'][i],owner='Clip' if i<2 else 'Manual',
                     members=group,targets=[],geometry_coverage=[])
        for pair in group:
            coverage = dict(object=pair['object'],mesh_index=len(data)//3,vertex_count=1)
            morph['geometry_coverage'].append(dict(coverage,position_sha256=sha256(struct.pack('<3f',1,0,0)).hexdigest()))
            morph['targets'].append(dict(coverage,position_offset_f32=len(data),has_normal_deltas=False))
            data.extend([1,0,0])
        morphs.append(morph)
    for i,name in enumerate(['Idle','Sit']):
        tracks=[]
        for k,pair in enumerate(members):
            tracks.append(dict(member=pair,offset_f32=len(data),count=i+1))
            data.extend(([0,1] if k<2 else [.2,.4]) if i else [0])
        clips.append(dict(index=i,name=name,first_frame=i,frame_count=i+1,fps=24,tracks=tracks))
    binary=struct.pack(f'<{len(data)}f',*data)
    doc=dict(version=2,vertex_count=4,morphs=morphs,required_members=members,clips=clips,
             iqm_sha256=sha256(raw).hexdigest(),data_sha256=sha256(binary).hexdigest())
    return doc,raw,binary,[(i,1) for i in range(4)],4,SimpleNamespace(
        automatic_only=False,morphs=None,list_morphs=False,data_name='test.bin')


SMALLEST_NORMAL = struct.unpack('<f', struct.pack('<I', 0x00800000))[0]
SMALLEST_SUBNORMAL = struct.unpack('<f', struct.pack('<I', 0x00000001))[0]


def make_iqm(mesh_names=('Body',), clip_frames=2, clip_names=('Idle',)):
    text = bytearray(b'\0')
    offsets = {}

    def add_text(value):
        if value not in offsets:
            offsets[value] = len(text)
            text.extend(value.encode() + b'\0')
        return offsets[value]

    mesh_blob = bytearray()
    first_vertex = 0
    for name in mesh_names:
        mesh_blob.extend(struct.pack('<6I', add_text(name), add_text(''), first_vertex, 1, 0, 0))
        first_vertex += 1
    anim_blob = bytearray()
    first_frame = 0
    for name in clip_names:
        anim_blob.extend(struct.pack('<3IfI', add_text(name), first_frame, clip_frames, 24.0, 0))
        first_frame += clip_frames
    ofs_text = 124
    padded = bytes(text) + b'\0' * ((-len(text)) % 4)
    ofs_meshes = ofs_text + len(padded)
    ofs_anims = ofs_meshes + len(mesh_blob)
    filesize = ofs_anims + len(anim_blob)
    header = struct.pack(
        '<16s27I', b'INTERQUAKEMODEL\0', 2, filesize, 0,
        len(text), ofs_text, len(mesh_names), ofs_meshes, 0, first_vertex, 0,
        0, 0, 0, 0, 0, 0, 0, len(clip_names), ofs_anims,
        first_frame, 0, 0, 0, 0, 0, 0, 0)
    return header + padded + bytes(mesh_blob) + bytes(anim_blob)


def v1_source(count, modes=None):
    modes = modes or {}
    data = bytearray()
    morphs = []
    for i in range(count):
        name = f'M{i}'
        mode = modes.get(name, 'normal')
        targets = []
        if mode != 'empty':
            if mode in ('zero', 'normal_only', 'tiny_normal', 'subnormal_normal'):
                pos = (0.0, 0.0, 0.0)
            elif mode == 'tiny_pos':
                pos = (SMALLEST_NORMAL, 0.0, 0.0)
            elif mode == 'subnormal_pos':
                pos = (SMALLEST_SUBNORMAL, 0.0, 0.0)
            else:
                pos = (1.0, 0.0, 0.0)
            has_normal = mode in ('normal_only', 'tiny_normal', 'subnormal_normal')
            position_offset = len(data) // 4
            data.extend(struct.pack('<3f', *pos))
            normal_offset = 0
            if has_normal:
                if mode == 'normal_only':
                    normal = (0.0, 1.0, 0.0)
                elif mode == 'tiny_normal':
                    normal = (0.0, SMALLEST_NORMAL, 0.0)
                else:
                    normal = (0.0, SMALLEST_SUBNORMAL, 0.0)
                normal_offset = len(data) // 4
                data.extend(struct.pack('<3f', *normal))
            targets.append(dict(mesh_index=0, vertex_count=1, has_normal_deltas=has_normal,
                                position_offset_f32=position_offset,
                                normal_offset_f32=normal_offset))
        morphs.append(dict(name=name, targets=targets))
    doc = dict(version=1, source='actor.iqm', binary='morphs.bin', morphs=morphs)
    return doc, bytes(data), [(0, 1)], 1


def v2_source(count, linked=True, linked_members=2, modes=None):
    modes = modes or {}
    data = bytearray()
    morphs = []
    auto_members = []
    mesh_names = ['Body']
    use_linked = linked and count >= 1
    manual_count = count - (1 if use_linked else 0)
    if use_linked:
        members = [dict(object=f'Auto{i}', key='Fit') for i in range(linked_members)]
        coverage, targets = [], []
        for j, pair in enumerate(members):
            payload = struct.pack('<3f', 1, 0, 0)
            offset = len(data) // 4
            data.extend(payload)
            cov = dict(object=pair['object'], mesh_index=j, vertex_count=1,
                       position_sha256=sha256(payload).hexdigest())
            coverage.append(cov)
            targets.append(dict(object=pair['object'], mesh_index=j, vertex_count=1,
                                has_normal_deltas=False, position_offset_f32=offset,
                                normal_offset_f32=0))
        morphs.append(dict(name='Linked', owner='Clip', members=members,
                           targets=targets, geometry_coverage=coverage))
        auto_members = members
        mesh_names = [pair['object'] for pair in members]
    for i in range(manual_count):
        name = f'M{i}'
        mode = modes.get(name, 'normal')
        targets = []
        if mode != 'empty':
            if mode in ('zero', 'normal_only', 'tiny_normal', 'subnormal_normal'):
                pos = (0.0, 0.0, 0.0)
            elif mode == 'tiny_pos':
                pos = (SMALLEST_NORMAL, 0.0, 0.0)
            elif mode == 'subnormal_pos':
                pos = (SMALLEST_SUBNORMAL, 0.0, 0.0)
            else:
                pos = (1.0, 0.0, 0.0)
            has_normal = mode in ('normal_only', 'tiny_normal', 'subnormal_normal')
            position_offset = len(data) // 4
            data.extend(struct.pack('<3f', *pos))
            normal_offset = 0
            if has_normal:
                if mode == 'normal_only':
                    normal = (0.0, 1.0, 0.0)
                elif mode == 'tiny_normal':
                    normal = (0.0, SMALLEST_NORMAL, 0.0)
                else:
                    normal = (0.0, SMALLEST_SUBNORMAL, 0.0)
                normal_offset = len(data) // 4
                data.extend(struct.pack('<3f', *normal))
            targets.append(dict(object='Face', mesh_index=0, vertex_count=1,
                                has_normal_deltas=has_normal,
                                position_offset_f32=position_offset,
                                normal_offset_f32=normal_offset))
        morphs.append(dict(name=name, owner='Manual',
                           members=[dict(object='Face', key=name)],
                           targets=targets, geometry_coverage=[]))
    frame_count = 2
    tracks = []
    for pair in auto_members:
        offset = len(data) // 4
        data.extend(struct.pack('<2f', 0.25, 0.5))
        tracks.append(dict(member=pair, offset_f32=offset, count=frame_count))
    raw = make_iqm(mesh_names, clip_frames=frame_count, clip_names=('Idle',))
    doc = dict(version=2, source='actor.iqm', binary='morphs.bin',
               vertex_count=len(mesh_names), morphs=morphs,
               required_members=auto_members,
               clips=[dict(index=0, name='Idle', first_frame=0,
                           frame_count=frame_count, fps=24, tracks=tracks)],
               iqm_sha256=sha256(raw).hexdigest(),
               data_sha256=sha256(bytes(data)).hexdigest())
    meshes = [(i, 1) for i in range(len(mesh_names))]
    args = SimpleNamespace(automatic_only=False, morphs=None, list_morphs=False,
                           data_name='morphs.bin')
    return doc, raw, bytes(data), meshes, len(mesh_names), args


def v2_auto_source(count):
    mesh_names = [f'Auto{i:03d}' for i in range(count)]
    data = bytearray()
    morphs = []
    required = []
    for i in range(count):
        pair = dict(object=f'Auto{i:03d}', key='Fit')
        payload = struct.pack('<3f', 1, 0, 0)
        offset = len(data) // 4
        data.extend(payload)
        cov = dict(object=pair['object'], mesh_index=i, vertex_count=1,
                   position_sha256=sha256(payload).hexdigest())
        morphs.append(dict(name=f'Auto{i:03d}', owner='Clip', members=[pair],
                           targets=[dict(object=pair['object'], mesh_index=i, vertex_count=1,
                                         has_normal_deltas=False, position_offset_f32=offset,
                                         normal_offset_f32=0)],
                           geometry_coverage=[cov]))
        required.append(pair)
    tracks = []
    for pair in required:
        offset = len(data) // 4
        data.extend(struct.pack('<2f', 0.25, 0.5))
        tracks.append(dict(member=pair, offset_f32=offset, count=2))
    raw = make_iqm(mesh_names, clip_frames=2, clip_names=('Idle',))
    doc = dict(version=2, source='actor.iqm', binary='morphs.bin', vertex_count=count,
               morphs=morphs, required_members=required,
               clips=[dict(index=0, name='Idle', first_frame=0, frame_count=2, fps=24,
                           tracks=tracks)],
               iqm_sha256=sha256(raw).hexdigest(),
               data_sha256=sha256(bytes(data)).hexdigest())
    meshes = [(i, 1) for i in range(count)]
    args = SimpleNamespace(automatic_only=False, morphs=None, list_morphs=False,
                           data_name='morphs.bin')
    return doc, raw, bytes(data), meshes, count, args


def invoke(argv):
    out, errors = io.StringIO(), io.StringIO()
    with patch.object(sys, 'argv', argv), contextlib.redirect_stdout(out), \
            contextlib.redirect_stderr(errors):
        code = m.main()
    return code, out.getvalue(), errors.getvalue()


def write_source(root, doc, raw, data, iqm_name='actor.iqm'):
    root.mkdir(parents=True, exist_ok=True)
    source = root / 'morphs.json'
    source.write_text(json.dumps(doc))
    (root / 'morphs.bin').write_bytes(data)
    iqm = root / iqm_name
    iqm.write_bytes(raw)
    return source, iqm


def morph_map(text):
    return {dict(record)['Name']: dict(record) for record in prime(text)['Morphs']}


class AnimatedTests(unittest.TestCase):
    def test_local_blocks(self):
        inputs=fixture()
        data,text=m.convert_animated(*inputs)
        self.assertEqual(data[48:],struct.pack('<6f',0,0,0,.2,1,.4))
        self.assertEqual([dict(c)['SampleOffset'] for c in prime(text)['Clips']],[12,14])
        inputs[-1].automatic_only=True
        self.assertEqual(m.convert_animated(*inputs)[0][36:],data[48:])

    def test_bad_inputs(self):
        for mutate in [lambda d:d['clips'][0]['tracks'].pop(),
                       lambda d:d['morphs'][0]['targets'].pop(),
                       lambda d:d['morphs'][0]['targets'][0].update(mesh_index=1),
                       lambda d:d['clips'][1].update(first_frame=0),
                       lambda d:d.update(data_sha256=''),
                       lambda d:d.update(iqm_sha256=''),
                       lambda d:d['morphs'][1].update(name='Dress'),
                       lambda d:d['morphs'][2].update(targets=[])]:
            inputs=fixture()
            mutate(inputs[0])
            with self.assertRaises(m.ConversionError):
                m.convert_animated(*inputs)
        for selection in ['Joy,Joy','Dress','Missing']:
            inputs=fixture()
            inputs[-1].morphs=selection
            with self.assertRaises(m.ConversionError):
                m.convert_animated(*inputs)

    def test_exact_binary32_threshold(self):
        for bits in [0x38D1B717,0x38D1B718]:
            doc,raw,data,*rest=fixture()
            binary=bytearray(data)
            struct.pack_into('<I',binary,13*4,bits)
            doc['data_sha256']=sha256(binary).hexdigest()
            if bits==0x38D1B717:
                m.convert_animated(doc,raw,binary,*rest)
            else:
                with self.assertRaisesRegex(m.ConversionError,'divergent'):
                    m.convert_animated(doc,raw,binary,*rest)

    def test_rollback(self):
        with tempfile.TemporaryDirectory() as tmp:
            a,b = Path(tmp)/'a',Path(tmp)/'b'
            a.write_bytes(b'original')
            replace = m.os.replace
            def interrupt(src,dest):
                if dest==b:
                    raise OSError('interrupted')
                replace(src,dest)
            with patch.object(m.os,'replace',interrupt), self.assertRaises(OSError):
                m.publish([(a,b'changed'),(b,b'new')],True)
            self.assertEqual(a.read_bytes(),b'original')
            self.assertFalse(b.exists())

    def test_omitted_buttons_before_and_after_repacking(self):
        doc,raw,data,meshes,n,args=fixture()
        binary,text=m.convert_animated(doc,raw,data,meshes,n,args)
        with tempfile.TemporaryDirectory() as tmp:
            metadata,payload = Path(tmp)/'test.morphs',Path(tmp)/'test.bin'
            payload.write_bytes(binary)
            metadata.write_text(text)
            m.verify_staged(doc,data,meshes,metadata,payload)
            removed = ' [[FirstVertex 1] [VertexCount 1] [HasNormalDeltas false] [PositionOffset 3] [NormalOffset 0]]'
            import re
            damaged = re.sub(r'\[(PositionOffset|SampleOffset) (\d+)\]',
                             lambda match:f'[{match[1]} {max(0,int(match[2])-3)}]',text.replace(removed,''))
            shorter=binary[:12]+binary[24:]
            damaged=damaged.replace(sha256(binary).hexdigest(),sha256(shorter).hexdigest())
            payload.write_bytes(shorter)
            metadata.write_text(damaged)
            with self.assertRaisesRegex(m.ConversionError,'Dress: Buttons'):
                m.verify_staged(doc,data,meshes,metadata,payload)
            payload.write_bytes(binary[:-4]+struct.pack('<f',.25))
            metadata.write_text(text.replace(sha256(binary).hexdigest(),sha256(payload.read_bytes()).hexdigest()))
            with self.assertRaisesRegex(m.ConversionError,'sample mismatch'):
                m.verify_staged(doc,data,meshes,metadata,payload)
        doc['morphs'][0]['targets'].pop()
        for g in doc['morphs'][1:]:
            g['targets'][0]['position_offset_f32']-=3
        for clip in doc['clips']:
            for track in clip['tracks']:
                track['offset_f32']-=3
        data=data[:12]+data[24:]
        doc['data_sha256']=sha256(data).hexdigest()
        with self.assertRaisesRegex(m.ConversionError,'Buttons'):
            m.convert_animated(doc,raw,data,meshes,n,args)

    def test_capacity_and_finite_data(self):
        import copy
        doc,raw,data,meshes,n,args=fixture()
        for i in range(125):
            control=copy.deepcopy(doc['morphs'][2])
            control['name']=control['members'][0]['key']=f'Extra{i}'
            control['targets'][0]['position_offset_f32']=len(data)//4
            data+=struct.pack('<3f',0,1,0)
            doc['morphs'].append(control)
        doc['data_sha256']=sha256(data).hexdigest()
        binary,text=m.convert_animated(doc,raw,data,meshes,n,args)
        self.assertEqual(len(prime(text)['Morphs']),128)
        control=copy.deepcopy(doc['morphs'][2])
        control['name']=control['members'][0]['key']='Extra125'
        control['targets'][0]['position_offset_f32']=len(data)//4
        data+=struct.pack('<3f',0,1,0)
        doc['morphs'].append(control)
        doc['data_sha256']=sha256(data).hexdigest()
        with self.assertRaisesRegex(m.ConversionError,
                r'2 required \+ 127 selected manual controls exceed 128.*remaining -1.*excess 1'):
            m.convert_animated(doc,raw,data,meshes,n,args)
        args.morphs=','.join('Extra'+str(i) for i in range(126))
        selected=prime(m.convert_animated(doc,raw,data,meshes,n,args)[1])['Morphs']
        self.assertEqual(len(selected),128)
        self.assertEqual([dict(x)['Name'] for x in selected[2:5]],['Extra0','Extra1','Extra2'])
        args.morphs=None
        for value in [0,float('nan'),float('inf')]:
            bad=struct.pack('<f',value)+data[4:]
            doc['data_sha256']=sha256(bad).hexdigest()
            with self.assertRaises(m.ConversionError):
                m.convert_animated(doc,raw,bad,meshes,n,args)

    def test_automatic_limit_without_manual_controls(self):
        for total in (8,9,128,129):
            doc,raw,_,_,_,args=fixture()
            args.automatic_only=True
            doc['required_members']=[]
            doc['morphs']=[]
            doc['vertex_count']=total
            data=[]
            for clip in doc['clips']:
                clip['tracks']=[]
            for i in range(total):
                name=f'Part{i:03d}'
                member=dict(object=name,key='Fit')
                doc['required_members'].append(member)
                coverage=dict(object=name,mesh_index=i,vertex_count=1)
                target=dict(coverage,position_offset_f32=len(data),has_normal_deltas=False)
                doc['morphs'].append(dict(name=name,owner='Clip',members=[member],
                                          geometry_coverage=[dict(coverage,position_sha256=sha256(struct.pack('<3f',1,0,0)).hexdigest())],targets=[target]))
                data.extend([1,0,0])
                for clip in doc['clips']:
                    count=clip['frame_count']
                    clip['tracks'].append(dict(member=member,count=count,offset_f32=len(data)))
                    data.extend([0]*count)
            binary=struct.pack(f'<{len(data)}f',*data)
            doc['data_sha256']=sha256(binary).hexdigest()
            inputs=doc,raw,binary,[(i,1) for i in range(total)],total,args
            if total<=128:
                self.assertEqual(prime(m.convert_animated(*inputs)[1])['AutomaticCount'],total)
            else:
                with self.assertRaisesRegex(m.ConversionError,'capacity.*129 required.*128 allowed.*Part128'):
                    m.convert_animated(*inputs)

    def test_legacy_selection(self):
        meshes,n=[(0,1)],1
        data=struct.pack('<6f',1,0,0,0,1,0)
        doc=dict(version=1,source='actor.iqm',binary='morphs.bin',morphs=[
            dict(name=name,targets=[dict(mesh_index=0,vertex_count=1,
                 position_offset_f32=offset,has_normal_deltas=False,normal_offset_f32=0)])
            for name,offset in [('Joy',0),('Cuff',3)]])
        selection=m.choose_morphs(['Joy','Cuff'],'Cuff,Joy')
        floats,body,_,_=m.convert(doc,data,meshes,n,selection)
        with tempfile.TemporaryDirectory() as tmp:
            output=Path(tmp)/'legacy.morphs'
            m.write_outputs(output,Path(tmp)/'legacy.bin',floats,body,False)
            self.assertEqual(prime(output.read_text())['Version'],1)

    def test_downgraded_animation_cannot_be_listed_or_published(self):
        import contextlib, io, json
        doc,raw,data,meshes,n,_ = fixture()
        doc['version'] = 1
        with self.assertRaisesRegex(m.ConversionError,'v1'):
            m.convert(doc,data,meshes,n,['Joy'])
        with tempfile.TemporaryDirectory() as tmp:
            root=Path(tmp)
            source=root/'morphs.json'
            source.write_text(json.dumps(doc))
            (root/'morphs.bin').write_bytes(data)
            (root/'actor.iqm').write_bytes(raw)
            output=root/'actor.morphs'
            output.write_text('previous')
            for options in [['--list-morphs'],['--morphs','Joy','--force']]:
                argv=['convert',str(source),str(root/'actor.iqm'),*options]
                errors=io.StringIO()
                with patch.object(sys,'argv',argv), contextlib.redirect_stderr(errors), patch.object(
                        m,'read_iqm_meshes',return_value=(n,meshes)):
                    self.assertEqual(m.main(),1)
                self.assertIn('v1',errors.getvalue())
                self.assertEqual(output.read_text(),'previous')
                self.assertFalse((root/'actor.morphs.bin').exists())

    def test_real_buttons_omission_when_cast_is_available(self):
        import os,json,copy
        from check_cast import check
        if not os.getenv('SUGOI_MORPH_FIXTURES'):
            self.skipTest('set SUGOI_MORPH_FIXTURES to exercise the Akane omission fixture')
        directory=Path(os.environ['SUGOI_MORPH_FIXTURES'])/'Akane'
        doc=m.load_json(directory/'morphs.json')
        n,meshes=m.read_iqm_meshes(directory/'Akane.iqm')
        raw=(directory/'Akane.iqm').read_bytes()
        data=(directory/'morphs.bin').read_bytes()
        args=SimpleNamespace(automatic_only=True,list_morphs=False,morphs=None,data_name='akane.morphs.bin')
        damaged=copy.deepcopy(doc)
        group=damaged['morphs'][0]
        self.assertEqual(len(group['members']),4)
        missing,=[t for t in group['targets'] if t['object']=='Akane | Waistcoat buttons']
        group['targets'].remove(missing)
        start=missing['position_offset_f32']
        size=missing['vertex_count']*(6 if missing['has_normal_deltas'] else 3)
        short=data[:start*4]+data[(start+size)*4:]
        for morph in damaged['morphs']:
            for t in morph['targets']:
                for field in ['position_offset_f32','normal_offset_f32']:
                    if t[field]>=start+size:
                        t[field]-=size
        for clip in damaged['clips']:
            for track in clip['tracks']:
                track['offset_f32']-=size
        damaged['data_sha256']=sha256(short).hexdigest()
        with self.assertRaisesRegex(m.ConversionError,'Waistcoat buttons'):
            m.convert_animated(damaged,raw,short,meshes,n,args)
        group['geometry_coverage']=[c for c in group['geometry_coverage'] if c['object']!=missing['object']]
        # Simulate a packing bug after input validation while retaining original member evidence.
        original=m.pack_geometry
        with patch.object(m,'pack_geometry') as pack:
            pack.side_effect=lambda d,b,*a:original(dict(d,morphs=damaged['morphs']),short,*a)
            binary,text=m.convert_animated(doc,raw,data,meshes,n,args)
        with tempfile.TemporaryDirectory() as tmp:
            dest=Path(tmp)/'Akane'
            dest.mkdir()
            manifest=dest/'akane.morphs'
            payload=dest/'akane.morphs.bin'
            manifest.write_text('previous')
            payload.write_bytes(b'previous')
            def validate(paths):
                m.verify_staged(doc,data,meshes,paths[manifest],paths[payload])
            with self.assertRaisesRegex(m.ConversionError,'Waistcoat buttons'):
                m.publish([(payload,binary),(manifest,text.encode())],True,validate)
            self.assertEqual(manifest.read_text(),'previous')
            self.assertEqual(payload.read_bytes(),b'previous')
            payload.write_bytes(binary)
            manifest.write_text(text)
            (dest/'Akane.iqm').write_bytes(raw)
            (dest/'morphs.json').write_text(json.dumps(doc))
            (dest/'morphs.bin').write_bytes(data)
            with self.assertRaises(AssertionError):
                check(Path(tmp),'Akane',{})

    def test_swapped_payloads_with_unchanged_binary(self):
        doc,raw,data,*rest=fixture()
        data=data[:12]+struct.pack('<f',2)+data[16:]
        doc['data_sha256']=sha256(data).hexdigest()
        group=doc['morphs'][0]
        group['geometry_coverage'][1]['position_sha256']=sha256(data[12:24]).hexdigest()
        m.convert_animated(doc,raw,data,*rest)
        a,b=group['targets']
        a['position_offset_f32'],b['position_offset_f32']=3,0
        with self.assertRaisesRegex(m.ConversionError,'Dress.*Body.*mesh 0'):
            m.convert_animated(doc,raw,data,*rest)

    def test_numeric_types_are_strict(self):
        for field,bad in [('index',0.0),('first_frame',False),('frame_count',True),('count',True)]:
            args=fixture()
            clip=args[0]['clips'][0]
            (clip['tracks'][0] if field=='count' else clip)[field]=bad
            with self.assertRaisesRegex(m.ConversionError,'Idle'):
                m.convert_animated(*args)

    def test_swapped_normal_blocks(self):
        doc,raw,data,*rest=fixture()
        group=doc['morphs'][0]
        for i,(target,entry) in enumerate(zip(group['targets'],group['geometry_coverage'])):
            normal=struct.pack('<3f',0,0,.125*(i+1))
            entry['normal_sha256']=sha256(normal).hexdigest()
            target.update(has_normal_deltas=True,normal_offset_f32=len(data)//4)
            data+=normal
        doc['data_sha256']=sha256(data).hexdigest()
        m.convert_animated(doc,raw,data,*rest)
        a,b=group['targets']
        a['normal_offset_f32'],b['normal_offset_f32']=b['normal_offset_f32'],a['normal_offset_f32']
        with self.assertRaisesRegex(m.ConversionError,'Dress.*Body.*mesh 0.*normal'):
            m.convert_animated(doc,raw,data,*rest)

class DuplicateFieldTests(unittest.TestCase):
    def test_duplicate_keys_block_listing_and_conversion_before_publication(self):
        import contextlib, io
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source = root / "morphs.json"
            outputs = [root / "actor.morphs", root / "actor.morphs.bin"]
            for path in outputs:
                path.write_bytes(b"previous")
            for key, envelope in [
                ("version", "{%s}"),
                ("position_offset_f32", '{"version":2,"morphs":[{"targets":[{%s}]}]}'),
                ("offset_f32", '{"version":2,"clips":[{"tracks":[{%s}]}]}'),
            ]:
                for first, second in [(99,2),(2,99),(2,2)]:
                    source.write_text(envelope % f'"{key}":{first},"{key}":{second}')
                    for flags in [["--list-morphs"],["--force"]]:
                        with self.subTest(key=key, first=first, second=second, flags=flags):
                            errors = io.StringIO()
                            argv = ["convert",str(source),str(root/"actor.iqm"),*flags]
                            with patch.object(sys,"argv",argv), contextlib.redirect_stderr(errors):
                                self.assertEqual(m.main(),1)
                            self.assertIn(str(source),errors.getvalue())
                            self.assertIn("duplicate",errors.getvalue())
                            self.assertIn(key,errors.getvalue())
                            for path in outputs:
                                self.assertEqual(path.read_bytes(),b"previous")

    def test_field_names_can_repeat_in_separate_records(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp)/"morphs.json"
            path.write_text('{"clips":[{"index":0},{"index":1}]}')
            self.assertEqual(m.load_json(path)["clips"],[{"index":0},{"index":1}])


class LibraryTests(unittest.TestCase):
    def test_v1_boundaries_and_capacity(self):
        for count in (0, 1, 8, 9, 57, 128):
            doc, data, meshes, vertices = v1_source(count)
            names = [f'M{i}' for i in range(count)]
            packed, body, morph_count, target_count = m.convert(
                doc, data, meshes, vertices, m.choose_morphs(names, None))
            self.assertEqual((morph_count, target_count, len(packed)),
                             (count, count, count * 3))
        doc, data, meshes, vertices = v1_source(129)
        names = [f'M{i}' for i in range(129)]
        with self.assertRaisesRegex(
                m.ConversionError,
                r'version 1: required 0, selected 129, remaining -1, excess 1'):
            m.convert(doc, data, meshes, vertices, names)
        explicit = [f'M{i}' for i in range(127, -1, -1)]
        _, body, morph_count, _ = m.convert(doc, data, meshes, vertices, explicit)
        self.assertEqual(morph_count, 128)
        self.assertLess(body.index('"M127"'), body.index('"M126"'))
        doc, data, meshes, vertices = v1_source(
            129, {'M0': 'empty', 'M1': 'zero'})
        _, body, morph_count, _ = m.convert(doc, data, meshes, vertices,
                                            [f'M{i}' for i in range(129)])
        self.assertEqual(morph_count, 127)
        self.assertNotIn('"M0"', body)
        self.assertNotIn('"M1"', body)

    def test_v2_boundaries_linked_and_manual_only(self):
        for linked in (True, False):
            for total in (0, 1, 8, 9, 57, 128):
                doc, raw, data, meshes, vertices, args = v2_source(total, linked=linked)
                binary, text = m.convert_animated(doc, raw, data, meshes, vertices, args)
                parsed = prime(text)
                self.assertEqual(len(parsed['Morphs']), total)
                self.assertEqual(parsed['AutomaticCount'],
                                 1 if linked and total >= 1 else 0)
            doc, raw, data, meshes, vertices, args = v2_source(129, linked=linked)
            required = 1 if linked else 0
            selected = 129 - required
            with self.assertRaisesRegex(
                    m.ConversionError,
                    rf'version 2.*{required} required \+ {selected} selected manual controls '
                    rf'exceed 128 \(remaining -1, excess 1\)'):
                m.convert_animated(doc, raw, data, meshes, vertices, args)
            args.morphs = ','.join(f'M{i}' for i in range(selected - 1))
            parsed = prime(m.convert_animated(doc, raw, data, meshes, vertices, args)[1])
            self.assertEqual(len(parsed['Morphs']), 128)
        doc, raw, data, meshes, vertices, args = v2_source(5)
        names = [dict(m)['Name'] for m in prime(
            m.convert_animated(doc, raw, data, meshes, vertices, args)[1])['Morphs']]
        self.assertEqual(names, ['Linked', 'M0', 'M1', 'M2', 'M3'])
        args.morphs = 'M3,M0,M2'
        names = [dict(m)['Name'] for m in prime(
            m.convert_animated(doc, raw, data, meshes, vertices, args)[1])['Morphs']]
        self.assertEqual(names, ['Linked', 'M3', 'M0', 'M2'])

    def test_v1_listing_selection_exclusions_and_tiny_values(self):
        doc, data, _, _ = v1_source(129)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, make_iqm(('Body',)), data)
            code, out, err = invoke(['convert', str(source), str(iqm), '--list-morphs'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('M128', out)
            self.assertIn('Skipped empty manual keys: (none)', out)
            self.assertIn('Required controls: 0', out)
            self.assertIn('Selected manual controls: 129', out)
            self.assertIn('Remaining manual allowance: -1', out)
            self.assertIn('Excess controls: 1', out)
            self.assertFalse((root / 'actor.morphs').exists())
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            for path in (manifest, payload):
                path.write_bytes(b'previous')
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual(code, 1)
            self.assertIn(str(source), err)
            self.assertIn('version 1', err)
            self.assertIn('required 0, selected 129, remaining -1, excess 1', err)
            self.assertIn('M0', err)
            self.assertEqual(manifest.read_bytes(), b'previous')
            self.assertEqual(payload.read_bytes(), b'previous')

        modes = {'M0': 'empty', 'M1': 'zero', 'M2': 'normal_only',
                 'M3': 'tiny_pos', 'M4': 'subnormal_pos',
                 'M5': 'tiny_normal', 'M6': 'subnormal_normal'}
        doc, data, _, _ = v1_source(129, modes)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, make_iqm(('Body',)), data)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('Skipped empty manual keys: M0, M1', out)
            self.assertIn('Selected manual controls: 127', out)
            self.assertIn('Remaining manual allowance: 1', out)
            output = prime(manifest.read_text())
            names = [dict(m)['Name'] for m in output['Morphs']]
            self.assertEqual(names, [f'M{i}' for i in range(129) if i not in (0, 1)])
            morphs = morph_map(manifest.read_text())
            binary = payload.read_bytes()
            self.assertIs(dict(morphs['M2']['Targets'][0])['HasNormalDeltas'], True)
            checks = [('M3', 'PositionOffset', 0, 0x00800000),
                      ('M4', 'PositionOffset', 0, 0x00000001),
                      ('M5', 'NormalOffset', 4, 0x00800000),
                      ('M6', 'NormalOffset', 4, 0x00000001)]
            for name, field, delta, bits in checks:
                target = dict(morphs[name]['Targets'][0])
                off = target[field] * 4 + delta
                self.assertEqual(struct.unpack_from('<I', binary, off)[0], bits,
                                 (name, field))
            # Explicitly selecting empty keys reports and skips them while preserving order.
            requested = [f'M{i}' for i in range(128, -1, -1)]
            code, out, err = invoke(['convert', str(source), str(iqm), '--morphs',
                                     ','.join(requested), '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('Skipped empty manual keys: M1, M0', out)
            names = [dict(m)['Name'] for m in prime(manifest.read_text())['Morphs']]
            self.assertEqual(len(names), 127)
            self.assertEqual(names[0], 'M128')
            self.assertEqual(names[-1], 'M2')
            # --automatic-only excludes every manual control on a manual-only export.
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '--automatic-only', '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            self.assertEqual(prime(manifest.read_text())['Morphs'], [])
            self.assertEqual(payload.read_bytes(), b'')
            self.assertIn('Selected manual controls: 0', out)
            # An explicit empty selection also yields an empty manual library.
            code, out, err = invoke(['convert', str(source), str(iqm), '--morphs', '',
                                     '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            self.assertEqual(prime(manifest.read_text())['Morphs'], [])
            self.assertEqual(payload.read_bytes(), b'')
            self.assertIn('Selected manual controls: 0', out)

    def test_v1_listing_reports_empty_names_and_rejects_bad_selection(self):
        doc, data, _, _ = v1_source(5, {'M1': 'empty', 'M2': 'zero'})
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, make_iqm(('Body',)), data)
            code, out, err = invoke(['convert', str(source), str(iqm), '--list-morphs'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('M1 (empty)', out)
            self.assertIn('M2 (empty)', out)
            self.assertIn('Skipped empty manual keys: M1, M2', out)
            self.assertIn('Selected manual controls: 3', out)
            self.assertIn('Remaining manual allowance: 125', out)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            for path in (manifest, payload):
                path.write_bytes(b'previous')
            for choice, pattern in [('M0,M0', r'duplicate.*M0'),
                                    ('Nope', r'unknown.*Nope')]:
                code, out, err = invoke(['convert', str(source), str(iqm),
                                         '--morphs', choice, '-o', str(manifest), '--force'])
                self.assertEqual(code, 1)
                self.assertIn(str(source), err)
                self.assertIn('version 1', err)
                self.assertRegex(err, pattern)
                self.assertEqual(manifest.read_bytes(), b'previous')
                self.assertEqual(payload.read_bytes(), b'previous')

    def test_v2_listing_selection_empty_and_round_trips(self):
        doc, raw, data, _, _, _ = v2_source(
            5, modes={'M1': 'empty', 'M2': 'normal_only', 'M3': 'zero'})
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, raw, data)
            code, out, err = invoke(['convert', str(source), str(iqm), '--list-morphs'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('Linked', out)
            self.assertIn('Manual M1', out)
            self.assertIn('Manual M3', out)
            self.assertEqual(out.count('(empty)'), 2)
            self.assertIn('Skipped empty manual keys: M1, M3', out)
            self.assertIn('Required controls: 1', out)
            self.assertIn('Selected manual controls: 2', out)
            self.assertIn('Remaining manual allowance: 125', out)
            self.assertFalse((root / 'actor.morphs').exists())
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('Skipped empty manual keys: M1, M3', out)
            final = prime(manifest.read_text())
            self.assertEqual([dict(m)['Name'] for m in final['Morphs']],
                             ['Linked', 'M0', 'M2'])
            self.assertEqual(final['AutomaticCount'], 1)
            morphs = morph_map(manifest.read_text())
            self.assertIs(dict(morphs['M2']['Targets'][0])['HasNormalDeltas'], True)
            # An explicit order applies only to manual controls after the automatic prefix.
            code, out, err = invoke(['convert', str(source), str(iqm), '--morphs',
                                     'M2,M1,M0', '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('Skipped empty manual keys: M1', out)
            self.assertEqual([dict(m)['Name'] for m in prime(manifest.read_text())['Morphs']],
                             ['Linked', 'M2', 'M0'])

        # SC-002 mixed trial: 127 usable manual + 1 empty + 1 required = 129 selected.
        doc, raw, data, _, _, _ = v2_source(
            129, modes={'M0': 'empty', 'M1': 'normal_only',
                        'M2': 'subnormal_pos', 'M3': 'tiny_normal'})
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, raw, data)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('Skipped empty manual keys: M0', out)
            self.assertIn('Required controls: 1', out)
            self.assertIn('Selected manual controls: 127', out)
            self.assertIn('Remaining manual allowance: 0', out)
            final = prime(manifest.read_text())
            self.assertEqual(len(final['Morphs']), 128)
            self.assertEqual(final['AutomaticCount'], 1)
            morphs = morph_map(manifest.read_text())
            self.assertIs(dict(morphs['M1']['Targets'][0])['HasNormalDeltas'], True)
            binary = payload.read_bytes()
            off = dict(morphs['M2']['Targets'][0])['PositionOffset'] * 4
            self.assertEqual(struct.unpack_from('<I', binary, off)[0], 0x00000001)
            off = dict(morphs['M3']['Targets'][0])['NormalOffset'] * 4 + 4
            self.assertEqual(struct.unpack_from('<I', binary, off)[0], 0x00800000)

    def test_v2_oversized_listing_and_failure_preserves_outputs(self):
        doc, raw, data, _, _, _ = v2_source(129)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, raw, data)
            code, out, err = invoke(['convert', str(source), str(iqm), '--list-morphs'])
            self.assertEqual((code, err), (0, ''))
            self.assertIn('Required controls: 1', out)
            self.assertIn('Selected manual controls: 128', out)
            self.assertIn('Remaining manual allowance: -1', out)
            self.assertIn('Excess controls: 1', out)
            self.assertIn('M127', out)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            for path in (manifest, payload):
                path.write_bytes(b'previous')
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual(code, 1)
            self.assertIn(str(source), err)
            self.assertIn('version 2', err)
            self.assertIn('1 required + 128 selected manual controls exceed 128', err)
            self.assertIn('remaining -1', err)
            self.assertIn('M0', err)
            self.assertIn('M127', err)
            self.assertEqual(manifest.read_bytes(), b'previous')
            self.assertEqual(payload.read_bytes(), b'previous')
            # --automatic-only remains valid when required controls fit.
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '--automatic-only', '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            final = prime(manifest.read_text())
            self.assertEqual(len(final['Morphs']), 1)
            self.assertEqual(final['AutomaticCount'], 1)
            self.assertEqual(dict(final['Morphs'][0])['Name'], 'Linked')

    def test_v2_automatic_only_on_manual_only_source(self):
        doc, raw, data, _, _, _ = v2_source(3, linked=False)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, raw, data)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '--automatic-only', '-o', str(manifest), '--force'])
            self.assertEqual((code, err), (0, ''))
            final = prime(manifest.read_text())
            self.assertEqual(final['Morphs'], [])
            self.assertEqual(final['AutomaticCount'], 0)
            self.assertEqual(payload.read_bytes(), b'')
            self.assertIn('Required controls: 0', out)

    def test_v1_structural_failures(self):
        cases = []
        doc, data, meshes, vertices = v1_source(3)
        doc['version'] = 2
        cases.append(('wrong version', doc, data, meshes, vertices, r'v1'))
        doc, data, meshes, vertices = v1_source(3)
        doc['clips'] = []
        cases.append(('v2 fields', doc, data, meshes, vertices, r'v1 cannot contain'))
        doc, data, meshes, vertices = v1_source(3)
        doc['morphs'][1]['name'] = 'M0'
        cases.append(('duplicate name', doc, data, meshes, vertices,
                      r'version 1: duplicate control M0'))
        doc, data, meshes, vertices = v1_source(3)
        del doc['morphs'][1]['targets']
        cases.append(('missing targets', doc, data, meshes, vertices,
                      r'version 1: M1: missing targets'))
        doc, data, meshes, vertices = v1_source(3)
        doc['morphs'][1]['targets'][0]['mesh_index'] = 9
        cases.append(('bad mesh', doc, data, meshes, vertices,
                      r'version 1: M1: invalid mesh 9'))
        doc, data, meshes, vertices = v1_source(3)
        doc['morphs'][1]['targets'][0]['vertex_count'] = 2
        cases.append(('bad count', doc, data, meshes, vertices,
                      r'version 1: M1: invalid vertex count 2'))
        doc, data, meshes, vertices = v1_source(3)
        doc['morphs'][1]['targets'].append(dict(doc['morphs'][1]['targets'][0]))
        cases.append(('overlap', doc, data, meshes, vertices,
                      r'version 1: M1: overlapping or invalid mesh 0'))
        doc, data, meshes, vertices = v1_source(3)
        doc['morphs'][1]['targets'][0]['position_offset_f32'] = 999
        cases.append(('bad offset', doc, data, meshes, vertices,
                      r"M1.*position.*runs past"))
        doc, data, meshes, vertices = v1_source(3)
        bad = bytearray(data)
        bad[:4] = struct.pack('<f', float('nan'))
        cases.append(('nonfinite', doc, bytes(bad), meshes, vertices,
                      r'version 1: M0: nonfinite position data on mesh 0'))
        doc, data, meshes, vertices = v1_source(3)
        doc['morphs'][1]['targets'][0].update(has_normal_deltas=True,
                                             normal_offset_f32=999)
        cases.append(('bad normal offset', doc, data, meshes, vertices,
                      r"M1.*normal.*runs past"))
        for label, doc, data, meshes, vertices, pattern in cases:
            with self.subTest(label=label):
                with self.assertRaisesRegex(m.ConversionError, pattern):
                    m.convert(doc, data, meshes, vertices, ['M0', 'M1'])
        doc, data, meshes, vertices = v1_source(3)
        with self.assertRaisesRegex(m.ConversionError, r'version 1: duplicate selection'):
            m.convert(doc, data, meshes, vertices, ['M0', 'M0'])
        with self.assertRaisesRegex(m.ConversionError, r'version 1: unknown control.*Nope'):
            m.convert(doc, data, meshes, vertices, ['Nope'])
        doc, data, meshes, vertices = v1_source(3)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            doc['morphs'][0]['targets'][0]['position_offset_f32'] = 999
            source, iqm = write_source(root, doc, make_iqm(('Body',)), data)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            for path in (manifest, payload):
                path.write_bytes(b'previous')
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual(code, 1)
            self.assertIn(str(source), err)
            self.assertIn('version 1', err)
            self.assertIn(str(iqm), err)
            self.assertIn(str(root / 'morphs.bin'), err)
            self.assertIn('M0', err)
            self.assertIn('runs past', err)
            self.assertEqual(manifest.read_bytes(), b'previous')
            self.assertEqual(payload.read_bytes(), b'previous')

    def test_v2_structural_and_identity_failures(self):
        doc, raw, data, meshes, vertices, args = v2_source(3)
        del doc['iqm_sha256']
        with self.assertRaisesRegex(m.ConversionError,
                r'version 2.*asset actor.iqm.*missing IQM or morph binary identity'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        del doc['data_sha256']
        with self.assertRaisesRegex(m.ConversionError, r'missing IQM or morph binary identity'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        doc['iqm_sha256'] = 'stale'
        args.iqm_path = 'actor.iqm'
        args.data_path = 'morphs.bin'
        with self.assertRaisesRegex(m.ConversionError,
                r'version 2.*asset actor.iqm.*stale IQM identity for actor.iqm'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        doc['data_sha256'] = 'stale'
        args.iqm_path = 'actor.iqm'
        args.data_path = 'morphs.bin'
        with self.assertRaisesRegex(m.ConversionError,
                r'version 2.*asset actor.iqm.*stale morph binary identity for morphs.bin'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        doc['morphs'][1]['name'] = 'Linked'
        with self.assertRaisesRegex(m.ConversionError, r'version 2.*duplicate or empty control Linked'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        doc['morphs'][1]['targets'][0]['mesh_index'] = 99
        with self.assertRaisesRegex(m.ConversionError, r'version 2.*M0: bad mesh 99'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        doc['morphs'][1]['targets'][0]['position_offset_f32'] = 9999
        with self.assertRaisesRegex(m.ConversionError, r'version 2.*M0 Face mesh 0: invalid range'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        doc['morphs'][1]['targets'].append(dict(doc['morphs'][1]['targets'][0]))
        with self.assertRaisesRegex(m.ConversionError, r'version 2.*M0: overlapping or invalid mesh 0'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        bad = bytearray(data)
        offset = doc['morphs'][1]['targets'][0]['position_offset_f32'] * 4
        bad[offset:offset + 4] = struct.pack('<f', float('nan'))
        doc['data_sha256'] = sha256(bytes(bad)).hexdigest()
        with self.assertRaisesRegex(m.ConversionError, r'version 2.*M0 Face mesh 0: nonfinite data'):
            m.convert_animated(doc, raw, bytes(bad), meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_source(3)
        doc['morphs'][0]['targets'][0]['position_offset_f32'] = 9999
        with self.assertRaisesRegex(m.ConversionError, r'version 2.*Linked Auto0 mesh 0: invalid range'):
            m.convert_animated(doc, raw, data, meshes, vertices, args)

    def test_oversized_automatic_groups(self):
        doc, raw, data, meshes, vertices, args = v2_auto_source(129)
        for automatic_only in (False, True):
            args.automatic_only = automatic_only
            with self.assertRaisesRegex(
                    m.ConversionError,
                    r'version 2.*automatic controls exceed capacity: 129 required, 128 allowed.*Auto0.*Auto128'):
                m.convert_animated(doc, raw, data, meshes, vertices, args)
        doc, raw, data, meshes, vertices, args = v2_auto_source(128)
        args.automatic_only = True
        final = prime(m.convert_animated(doc, raw, data, meshes, vertices, args)[1])
        self.assertEqual(len(final['Morphs']), 128)
        self.assertEqual(final['AutomaticCount'], 128)

    def test_v2_main_diagnostics_and_rollback(self):
        doc, raw, data, _, _, _ = v2_source(3)
        doc['iqm_sha256'] = 'stale'
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, raw, data)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            for path in (manifest, payload):
                path.write_bytes(b'previous')
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual(code, 1)
            self.assertIn(str(source), err)
            self.assertIn('version 2', err)
            self.assertIn(str(iqm), err)
            self.assertIn(str(root / 'morphs.bin'), err)
            self.assertIn('stale IQM identity', err)
            self.assertEqual(manifest.read_bytes(), b'previous')
            self.assertEqual(payload.read_bytes(), b'previous')
        doc, raw, data, _, _, _ = v2_source(3)
        doc['morphs'][1]['targets'][0]['position_offset_f32'] = 9999
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, raw, data)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            for path in (manifest, payload):
                path.write_bytes(b'previous')
            code, out, err = invoke(['convert', str(source), str(iqm),
                                     '-o', str(manifest), '--force'])
            self.assertEqual(code, 1)
            self.assertIn(str(source), err)
            self.assertIn('version 2', err)
            self.assertIn('M0', err)
            self.assertIn('invalid range', err)
            self.assertEqual(manifest.read_bytes(), b'previous')
            self.assertEqual(payload.read_bytes(), b'previous')
        # A staged verification failure must not replace prior outputs.
        doc, raw, data, _, _, _ = v2_source(3)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            source, iqm = write_source(root, doc, raw, data)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            for path in (manifest, payload):
                path.write_bytes(b'previous')
            with patch.object(m, 'verify_staged', side_effect=m.ConversionError('tampered')):
                code, out, err = invoke(['convert', str(source), str(iqm),
                                         '-o', str(manifest), '--force'])
            self.assertEqual(code, 1)
            self.assertIn('tampered', err)
            self.assertEqual(manifest.read_bytes(), b'previous')
            self.assertEqual(payload.read_bytes(), b'previous')

    def test_staged_manual_validation(self):
        doc, raw, data, meshes, vertices, args = v2_source(3)
        binary, text = m.convert_animated(doc, raw, data, meshes, vertices, args)
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            manifest, payload = root / 'out.morphs', root / 'out.morphs.bin'
            payload.write_bytes(binary)
            manifest.write_text(text)
            m.verify_staged(doc, data, meshes, manifest, payload)
            import re
            tampered = re.sub(r'(\[Name "M0"\].*?\[PositionOffset )(\d+)',
                              lambda match: match.group(1) + str(int(match.group(2)) + 1),
                              text, count=1, flags=re.S)
            self.assertNotEqual(tampered, text)
            manifest.write_text(tampered)
            with self.assertRaisesRegex(m.ConversionError, r'M0.*Position'):
                m.verify_staged(doc, data, meshes, manifest, payload)
        vdoc, vdata, vmeshes, vvertices = v1_source(2)
        packed, body, _, _ = m.convert(vdoc, vdata, vmeshes, vvertices, ['M0', 'M1'])
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            manifest, payload = root / 'a.morphs', root / 'a.morphs.bin'
            m.write_outputs(manifest, payload, packed, body, True,
                            lambda paths: m.verify_v1_staged(
                                vdoc, vdata, vmeshes, ['M0', 'M1'],
                                paths[manifest], paths[payload]))
            tampered = manifest.read_text().replace('[PositionOffset 0]',
                                                     '[PositionOffset 1]', 1)
            manifest.write_text(tampered)
            with self.assertRaisesRegex(m.ConversionError, r'M0 mesh 0 Position'):
                m.verify_v1_staged(vdoc, vdata, vmeshes, ['M0', 'M1'], manifest, payload)

    def test_smallest_positive_float32_values_are_retained(self):
        self.assertEqual(struct.pack('<I', 0x00800000), struct.pack('<f', SMALLEST_NORMAL))
        self.assertEqual(struct.pack('<I', 0x00000001), struct.pack('<f', SMALLEST_SUBNORMAL))
        modes = {'M0': 'empty', 'M1': 'zero', 'M2': 'normal_only',
                 'M3': 'tiny_pos', 'M4': 'subnormal_pos',
                 'M5': 'tiny_normal', 'M6': 'subnormal_normal'}
        for linked in (False, True):
            doc, raw, data, meshes, vertices, args = v2_source(
                8 if linked else 7, linked=linked, modes=modes)
            binary, text = m.convert_animated(doc, raw, data, meshes, vertices, args)
            parsed = prime(text)
            names = [dict(m)['Name'] for m in parsed['Morphs']]
            self.assertEqual(len(names), 6 if linked else 5)
            self.assertNotIn('M0', names)
            self.assertNotIn('M1', names)
            morphs = {dict(m)['Name']: dict(m) for m in parsed['Morphs']}
            self.assertIs(dict(morphs['M2']['Targets'][0])['HasNormalDeltas'], True)
            def bits(name, field, delta=0):
                target = dict(morphs[name]['Targets'][0])
                off = int(target[field]) * 4 + delta
                return struct.unpack_from('<I', binary, off)[0]
            self.assertEqual(bits('M3', 'PositionOffset'), 0x00800000)
            self.assertEqual(bits('M4', 'PositionOffset'), 0x00000001)
            self.assertEqual(bits('M5', 'NormalOffset', 4), 0x00800000)
            self.assertEqual(bits('M6', 'NormalOffset', 4), 0x00000001)
