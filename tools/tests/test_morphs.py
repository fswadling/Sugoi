import unittest,sys,struct,tempfile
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
        for i in range(6):
            control=copy.deepcopy(doc['morphs'][2])
            control['name']=control['members'][0]['key']=f'Extra{i}'
            control['targets'][0]['position_offset_f32']=len(data)//4
            data+=struct.pack('<3f',0,1,0)
            doc['morphs'].append(control)
        doc['data_sha256']=sha256(data).hexdigest()
        with self.assertRaisesRegex(m.ConversionError,'allowance: 6'):
            m.convert_animated(doc,raw,data,meshes,n,args)
        args.morphs=','.join('Extra'+str(i) for i in range(6))
        self.assertEqual(len(prime(m.convert_animated(doc,raw,data,meshes,n,args)[1])['Morphs']),8)
        for value in [0,float('nan'),float('inf')]:
            bad=struct.pack('<f',value)+data[4:]
            doc['data_sha256']=sha256(bad).hexdigest()
            with self.assertRaises(m.ConversionError):
                m.convert_animated(doc,raw,bad,meshes,n,args)

    def test_automatic_limit_without_manual_controls(self):
        for total in (8,9):
            doc,raw,_,_,_,args=fixture()
            args.automatic_only=True
            doc['required_members']=[]
            doc['morphs']=[]
            doc['vertex_count']=total
            data=[]
            for clip in doc['clips']:
                clip['tracks']=[]
            for i in range(total):
                name='Part'+str(i)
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
            if total==8:
                self.assertEqual(prime(m.convert_animated(*inputs)[1])['AutomaticCount'],8)
            else:
                with self.assertRaisesRegex(m.ConversionError,'capacity'):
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
