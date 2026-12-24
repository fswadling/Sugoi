"""Run with Blender --background --factory-startup --disable-autoexec --python-exit-code 1."""
import bpy, sys, struct, tempfile
from pathlib import Path
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
sys.path.insert(0,str(Path(__file__).resolve().parent))
import iqm_export_with_morphs as exporter
import morphs_to_sugoi as convert
from test_embedded_iqm import parse_embedded

SMALLEST_NORMAL = struct.unpack('<f', struct.pack('<I', 0x00800000))[0]
SMALLEST_SUBNORMAL = struct.unpack('<f', struct.pack('<I', 0x00000001))[0]


def fixture(root):
    import struct, json
    import numpy as np
    context = bpy.context
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.object.armature_add()
    rig = context.object
    hip = rig.pose.bones[0]
    for f,x in [(1,0),(2,.5),(3,1)]:
        hip.location.x = x
        hip.keyframe_insert('location',frame=f)
    action = rig.animation_data.action
    action.name = 'Test | Sit'
    action.use_fake_user = True
    objects = []
    for i,name in enumerate(['Body','Buttons','Edging','Waistcoat']):
        bpy.ops.mesh.primitive_cube_add()
        obj = context.object
        obj.name = name
        objects.append(obj)
        obj.data.materials.append(bpy.data.materials.new(name))
        if not i:
            obj.data.materials.append(bpy.data.materials.new('Split'))
            obj.data.polygons[0].material_index=1
        obj.vertex_groups.new(name=hip.name).add(list(range(8)),1,'REPLACE')
        obj.shape_key_add(name='Basis')
        key = obj.shape_key_add(name='Skirt' if not i else 'Fit')
        for point in key.data:
            point.co.x += .125
        driver = key.driver_add('value').driver
        driver.type = 'AVERAGE'
        var = driver.variables.new()
        var.type = 'SINGLE_PROP'
        target = var.targets[0]
        if not i:
            target.id = rig
            target.data_path = hip.path_from_id('location')+'[0]'
        else:
            target.id_type = 'KEY'
            target.id = objects[0].data.shape_keys
            target.data_path = 'key_blocks["Skirt"].value'
        if i==2:
            obj.modifiers.new("Smooth","SUBSURF")
        if i==3:
            mask=obj.modifiers.new("Mask","MASK")
            mask.vertex_group=hip.name
        if i==1:
            obj.modifiers.new('Thickness','SOLIDIFY')
    for obj in objects+[rig]:
        obj.select_set(True)
    path = root/'test.iqm'
    def export(spec):
        exporter.exportIQM(context,str(path),usemods=True,usebbox=False,animspecs=spec)
        doc = json.loads((root/'morphs.json').read_text())
        data = (root/'morphs.bin').read_bytes()
        return doc,data
    context.scene.frame_set(3)
    doc,data = export(action.name)
    assert context.scene.frame_current==3 and rig.animation_data.action==action
    control, = doc['morphs']
    assert len(control['members'])==4 and len(control['geometry_coverage'])==5
    for track in doc['clips'][0]['tracks']:
        assert np.allclose(struct.unpack_from('<3f',data,4*track['offset_f32']),(0,.5,1),atol=1e-6)
    # Independently evaluate the original scene at zero and one. The exporter
    # reorders and splits vertices, so compare within each object/material.
    raw = path.read_bytes()
    meshes = struct.unpack_from('<I',raw,40)[0]
    arrays = struct.unpack_from('<I',raw,52)[0]
    positions = struct.unpack_from('<I',raw,arrays+16)[0]
    for t in control['targets']:
        xyz = np.frombuffer(data,dtype='<f4',count=t['vertex_count']*3,offset=t['position_offset_f32']*4)
        assert np.allclose(xyz.reshape(-1,3),[.125,0,0],atol=.0001)
        first,n=struct.unpack_from('<II',raw,meshes+t['mesh_index']*24+8)
        base_xyz=np.frombuffer(raw,dtype='<f4',count=n*3,offset=positions+12*first).reshape(-1,3)
        for frame,actual in [(1,base_xyz),(3,base_xyz+xyz.reshape(-1,3))]:
            context.scene.frame_set(frame)
            obj=bpy.data.objects[t['object']].evaluated_get(context.evaluated_depsgraph_get())
            expected=np.array([tuple(obj.matrix_world @ v.co) for v in obj.data.vertices])
            distances=np.linalg.norm(actual[:,None,:]-expected[None,:,:],axis=2)
            assert distances.min(axis=1).max()<=.0001,t
    context.scene.frame_set(1)
    assert (doc,data)==export(action.name)
    extra = objects[0].shape_key_add(name='Direct')
    extra.data[1].co.z += .1
    for f,value in [(1,0),(2,.25),(3,.75)]:
        extra.value = value
        extra.keyframe_insert('value',frame=f)
    owner = objects[0].data.shape_keys
    companion = owner.animation_data.action
    companion.name = action.name+' | Keys | Body'
    companion.use_fake_user=True
    desk = action.copy()
    desk.name = 'Test | Desk | Sit'
    desk.use_fake_user=True
    doc,data = export(action.name+':2:3,'+desk.name)
    assert len(doc['morphs'])==2
    for clip,expected in zip(doc['clips'],[(.25,.75),(0,0,0)]):
        track, = [t for t in clip['tracks'] if t['member']['key']=='Direct']
        assert struct.unpack_from(f"<{len(expected)}f",data,4*track['offset_f32'])==expected
    assert owner.animation_data.action==companion
    before = path.read_bytes()
    try:
        export('Unknown')
        raise AssertionError("missing action accepted")
    except ValueError:
        assert path.read_bytes()==before
    roots={1:'A',2:'A',3:'B'}
    for bits,count in [(0x38D1B717,2),(0x38D1B718,3)]:
        value,=struct.unpack('<f',struct.pack('<I',bits))
        assert len(exporter.linked_groups(roots,roots,{1:[0],2:[value],3:[0]}))==count
    ids=np.array([1,2,3])
    indices=np.array([0,1,2])
    coords=np.array([[2,3,0],[5,7,2],[3,8,1]])
    base=(coords,coords,(indices,[0],ids,ids))
    unit=(coords[::-1],coords[::-1],(indices,[0],ids[::-1],ids[::-1]))
    assert np.array_equal(exporter.align_geometry('permutation',base,unit,False)[0],coords)
    try:
        exporter.align_geometry('lost',base,(coords,coords,(indices,[0],ids*0,ids*0)),False)
        raise AssertionError("ambiguous provenance accepted")
    except ValueError:
        pass

    # Exercise the pre-slot action API on versions that only expose layered actions.
    from types import SimpleNamespace
    assert exporter.slot_curves(SimpleNamespace(fcurves=[1,2]),None)==[1,2]
    # Explicitly bound slot on the skeletal action, competing with an exact companion.
    def reject(call, reason):
        try:
            call()
        except ValueError as exc:
            assert reason in str(exc),exc
        else:
            raise AssertionError(reason)
    if hasattr(action,'slots'):
        slot=action.slots.new('KEY',owner.name)
        reject(lambda: exporter.Capture(objects,action.name),'conflicting')
        companion.name = 'Unrelated'
        bag = action.layers[0].strips[0].channelbag(slot,ensure=True)
        curve=bag.fcurves.new(extra.path_from_id('value'),index=0)
        curve.keyframe_points.insert(1,.375)
        doc,data=export(action.name)
        track, = [t for t in doc['clips'][0]['tracks'] if t['member']['key']=='Direct']
        assert abs(struct.unpack_from('<f',data,4*track['offset_f32'])[0]-.375)<.0001
        action.slots.remove(slot)
        companion.name = action.name+' | Keys | Body'
        slot=action.slots.new('KEY','Unrelated')
        reject(lambda: exporter.Capture(objects,action.name),'unattached')
        action.slots.remove(slot)
    reject(lambda: export(action.name+','+action.name),'duplicate clip')
    reject(lambda: export(action.name+':3:2'),'reversed')
    # Failure after writing the staged IQM leaves the original triplet and rig untouched.
    from unittest.mock import patch
    def bindings():
        return [(o.animation_data.action, getattr(o.animation_data,'action_slot',None))
                for o in (rig,owner)]
    assigned = bindings()
    if hasattr(action,'slots'):
        for o in (rig,owner):
            o.animation_data.action_slot = None
        unbound = bindings()
        assert all(slot is None for _,slot in unbound)
        export(action.name)
        assert bindings()==unbound
    before = {p.name:p.read_bytes() for p in root.iterdir()}
    state = (len(bpy.data.meshes),context.scene.frame_current,rig.animation_data.action,rig.data.pose_position)
    with patch.object(exporter,'align_geometry',side_effect=ValueError('changed topology')):
        reject(lambda: export(action.name),'changed topology')
    assert before=={p.name:p.read_bytes() for p in root.iterdir()}
    assert state==(len(bpy.data.meshes),context.scene.frame_current,rig.animation_data.action,rig.data.pose_position)
    if hasattr(action,'slots'):
        assert bindings()==unbound
        for o,(act,slot) in zip((rig,owner),assigned):
            exporter.assign(o,act,slot)
        with patch.object(exporter,'align_geometry',side_effect=ValueError('changed topology')):
            reject(lambda: export(action.name),'changed topology')
        assert bindings()==assigned
    prior = bindings()
    for suffix in (':bad:3',':1:bad',':::bad',':::nan',':::0',':::1e40'):
        with patch.object(exporter,'collectAnim',side_effect=AssertionError('sampled invalid timing')):
            reject(lambda: export(action.name+suffix),action.name)
        assert bindings()==prior and context.scene.frame_current==state[1]
        assert before=={p.name:p.read_bytes() for p in root.iterdir()}
    for suffix in (':2:', '::2', ':::30'):
        timing,_=export(action.name+suffix)
        assert timing['clips'][0]['frame_count']==(3 if suffix==':::30' else 2)
    def pairs(count):
        return [(f'Part{i:03d}','Fit') for i in range(count)]
    for count in (8,9,128):
        required=pairs(count)
        roots={pair:pair for pair in required}
        samples={pair:[0.0] for pair in required}
        assert len(exporter.linked_groups(required,roots,samples))==count
    linked_pairs=pairs(4)
    linked_roots={pair:'root' for pair in linked_pairs}
    linked_samples={pair:[0.0,0.25] for pair in linked_pairs}
    assert exporter.linked_groups(linked_pairs,linked_roots,linked_samples)==[linked_pairs]
    too_many=pairs(129)
    roots={pair:pair for pair in too_many}
    samples={pair:[0.0] for pair in too_many}
    try:
        exporter.linked_groups(too_many,roots,samples)
        raise AssertionError('129 automatic controls accepted')
    except ValueError as exc:
        message=str(exc)
        assert 'More than 128' in message and 'Part000' in message and 'Part128' in message, message
    assert len(exporter.linked_groups([0,1],{0:1,1:1},{0:[0,0],1:[0,.001]}))==2
    # Independently keyed owners remain distinct even when their values agree.
    manual = objects[1].shape_key_add(name='Direct')
    manual.data[0].co.y += .2
    manual.value=.25
    manual.keyframe_insert('value',frame=2)
    unrelated = objects[1].data.shape_keys.animation_data.action
    unrelated.name='Other | Keys | Buttons'
    cap=exporter.Capture(objects,action.name)
    assert ('Buttons','Direct') not in cap.required
    unrelated.name=action.name+' | Keys | Buttons'
    cap=exporter.Capture(objects,action.name)
    assert cap.roots['Buttons','Direct']!=cap.roots['Body','Direct']
    if hasattr(action,'slots'):
        # Identical value paths cannot establish ownership of a companion.
        companion.name='Detached'
        unrelated.name=action.name+' | Keys | Body'
        try:
            exporter.Capture(objects,action.name)
            raise AssertionError('wrong companion owner accepted')
        except ValueError as exc:
            assert all(x in str(exc) for x in [action.name,'Body',unrelated.slots[0].identifier]),exc
        finally:
            unrelated.name=action.name+' | Keys | Buttons'
            companion.name=action.name+' | Keys | Body'
    # A constant expression has no shared driver provenance.
    constant=objects[2].shape_key_add(name='Constant')
    constant.data[0].co.z += .1
    driver=constant.driver_add('value').driver
    driver.type='SCRIPTED'
    driver.expression='0.25'
    doc,data=export(action.name)
    track, = [t for t in doc['clips'][0]['tracks'] if t['member']['key']=='Constant']
    samples=struct.unpack_from('<3f',data,4*track['offset_f32'])
    assert np.allclose(samples,.25,atol=.000001),samples
    # A flat smooth pair folds along a sharp edge. Both endpoints need two normals.
    mesh=bpy.data.meshes.new('Seam')
    mesh.from_pydata([(0,0,0),(1,0,0),(0,1,0),(0,-1,0)],[],[(0,1,2),(1,0,3)])
    seam=bpy.data.objects.new('Seam',mesh)
    context.scene.collection.objects.link(seam)
    seam.select_set(True)
    mesh.materials.append(bpy.data.materials.new('Fabric'))
    for poly in mesh.polygons:
        poly.use_smooth=True
    for edge in mesh.edges:
        edge.use_edge_sharp=set(edge.vertices)=={0,1}
    seam.vertex_groups.new(name=hip.name).add(list(range(4)),1,'REPLACE')
    seam.shape_key_add(name='Basis')
    fold=seam.shape_key_add(name='Fold')
    fold.data[3].co.z=1
    driver=fold.driver_add('value').driver
    driver.type='SCRIPTED'
    driver.expression='1.0'
    doc,data=export(action.name)
    control,=[g for g in doc['morphs'] if g['name']=='Fold']
    t,=control['targets']
    assert t['vertex_count']==6 and t['has_normal_deltas']
    raw=path.read_bytes()
    first=struct.unpack_from('<I',raw,struct.unpack_from('<I',raw,40)[0]+24*t['mesh_index']+8)[0]
    arrays=struct.unpack_from('<I',raw,52)[0]
    def attribute(kind):
        offset=struct.unpack_from('<I',raw,arrays+kind*20+16)[0]
        return np.frombuffer(raw,dtype='<f4',count=18,offset=offset+12*first).reshape(-1,3)
    pos=attribute(0)
    normals=attribute(2)+np.frombuffer(data,dtype='<f4',count=18,offset=4*t['normal_offset_f32']).reshape(-1,3)
    for endpoint in (0,1):
        pair=normals[(pos[:,0]==endpoint)&(pos[:,1]==0)]
        assert len(pair)==2
        assert np.allclose(pair[np.argsort(pair[:,1])],[[0,0,1],[0,2**-.5,2**-.5]],atol=1e-6),pair

    # A missing input and a cycle must be rejected before attempting to evaluate the graph.
    target=owner.animation_data.drivers[0].driver.variables[0].targets[0]
    target.id=None
    reject(lambda: exporter.Capture(objects,action.name),'missing driver input')
    target.id_type='KEY'
    target.id=objects[1].data.shape_keys
    target.data_path='key_blocks["Fit"].value'
    reject(lambda: exporter.Capture(objects,action.name),'cycle')


def cast(source, root, names):
    for actor in [n for n in names if n!='--seated'] or ['Akane','Rei','Mari','Natsuki']:
        bpy.ops.wm.open_mainfile(filepath=str(source/actor/(actor+'.blend')),use_scripts=False)
        context = bpy.context
        for obj in context.view_layer.objects:
            obj.select_set(obj.type in ('ARMATURE','MESH'))
        actions = ','.join(actor+' | '+a for a in ['Idle','SitDown','SitIdle','StandUp'])
        rig = exporter.findArmature(context)
        seated = '--seated' in names
        start = bpy.data.actions[actor+(' | SitIdle' if seated else ' | Idle')]
        exporter.assign(rig,start,start.slots[0] if getattr(start,'slots',[]) else None)
        context.scene.frame_set(49 if seated else 1)
        dest = root/actor
        dest.mkdir(parents=True,exist_ok=True)
        iqm = dest/(actor+'.iqm')
        before = (context.scene.frame_current,len(bpy.data.objects),len(bpy.data.meshes))
        exporter.exportIQM(context,str(iqm),usemods=True,usebbox=False,animspecs=actions)
        assert before == (context.scene.frame_current,len(bpy.data.objects),len(bpy.data.meshes))
        sys.argv = ['convert',str(dest/'morphs.json'),str(iqm),'--automatic-only']
        assert convert.main()==0
        assert not (dest/(actor.lower()+'.morphs')).exists()
        assert not (dest/(actor.lower()+'.morphs.bin')).exists()
        assert parse_embedded(iqm.read_bytes())['names']


def build_scene(automatic=0, linked=0, manual=()):
    context=bpy.context
    bpy.ops.wm.read_factory_settings(use_empty=True)
    bpy.ops.object.armature_add()
    rig=context.object
    hip=rig.pose.bones[0]
    for frame,x in [(1,0.0),(2,.5),(3,1.0)]:
        hip.location.x=x
        hip.keyframe_insert('location',frame=frame)
    action=rig.animation_data.action
    action.name='Cap | Idle'
    action.use_fake_user=True
    mesh=bpy.data.meshes.new('Body')
    mesh.from_pydata([(0,0,0),(1,0,0),(0,1,0)],[],[(0,1,2)])
    mesh.update()
    obj=bpy.data.objects.new('Body',mesh)
    context.scene.collection.objects.link(obj)
    mesh.materials.append(bpy.data.materials.new('Body'))
    obj.vertex_groups.new(name=hip.name).add([0,1,2],1.0,'REPLACE')
    obj.shape_key_add(name='Basis')
    for i in range(automatic):
        key=obj.shape_key_add(name=f'Auto{i:03d}',from_mix=False)
        key.data[1].co.x=1.0+0.001*(i+1)
        driver=key.driver_add('value').driver
        driver.type='SCRIPTED'
        driver.expression='0.25'
    for i in range(linked):
        key=obj.shape_key_add(name=f'Linked{i:03d}',from_mix=False)
        key.data[1].co.x=1.0+0.01*(i+1)
        driver=key.driver_add('value').driver
        driver.type='AVERAGE'
        var=driver.variables.new()
        var.type='SINGLE_PROP'
        target=var.targets[0]
        target.id=rig
        target.data_path=hip.path_from_id('location')+'[0]'
    for name,mode in manual:
        key=obj.shape_key_add(name=name,from_mix=False)
        if mode=='empty':
            continue
        if mode=='tiny_normal':
            key.data[0].co.x=SMALLEST_NORMAL
        elif mode=='tiny_subnormal':
            key.data[0].co.x=SMALLEST_SUBNORMAL
        else:
            key.data[2].co.y=1.125
    for item in (obj,rig):
        item.select_set(True)
    context.scene.frame_set(1)
    return context,rig,action,obj


def library_fixture(root):
    import contextlib, io, json
    from unittest.mock import patch
    assert struct.unpack('<f',struct.pack('<I',0x00800000))[0]==SMALLEST_NORMAL
    assert struct.unpack('<f',struct.pack('<I',0x00000001))[0]==SMALLEST_SUBNORMAL

    def export_scene(context,path,animspecs=None,useskel=True):
        path.parent.mkdir(parents=True,exist_ok=True)
        out=io.StringIO()
        with contextlib.redirect_stdout(out):
            exporter.exportIQM(context,str(path),usemods=True,usebbox=False,
                               useskel=useskel,animspecs=animspecs)
        doc=json.loads((path.parent/'morphs.json').read_text())
        data=(path.parent/'morphs.bin').read_bytes()
        return doc,data,out.getvalue()

    def convert_export(directory,iqm,options):
        argv=['convert',str(directory/'morphs.json'),str(iqm),*options]
        out,err=io.StringIO(),io.StringIO()
        with patch.object(sys,'argv',argv), contextlib.redirect_stdout(out), \
                contextlib.redirect_stderr(err):
            code=convert.main()
        if code==0:
            assert not list(directory.glob('*.morphs'))
            assert not list(directory.glob('*.morphs.bin'))
        return code,out.getvalue(),err.getvalue()

    optional=[('OptNormal','normal'),('OptEmpty','empty'),('OptTiny','tiny_normal')]
    for automatic in (8,9,128):
        context,rig,action,obj=build_scene(automatic=automatic,manual=optional)
        dest=root/f'capacity-{automatic}'
        doc,data,text=export_scene(context,dest/'cap.iqm',animspecs=action.name)
        auto=[m for m in doc['morphs'] if m['owner']=='Clip']
        assert len(auto)==automatic,(len(auto),automatic)
        line=f'{automatic} required automatic controls, {128-automatic} manual slots available'
        assert line in text,text
        assert text.index(line)<text.index('(empty)'),text
        manual={m['name']:m for m in doc['morphs'] if m['owner']=='Manual'}
        assert set(manual)=={'OptNormal','OptEmpty','OptTiny'},manual.keys()
        assert manual['OptEmpty']['targets']==[]
        assert manual['OptNormal']['targets'] and manual['OptTiny']['targets']
        if automatic==128:
            before=(dest/'cap.iqm').read_bytes()
            code,out,err=convert_export(dest,dest/'cap.iqm',['--list-morphs'])
            assert code==0,err
            assert (dest/'cap.iqm').read_bytes()==before
            assert 'Required controls: 128' in out
            assert 'Selected manual controls: 2' in out
            assert 'Remaining manual allowance: -2' in out
            assert 'Excess controls: 2' in out
            assert 'Skipped empty manual keys: OptEmpty' in out
            code,out,err=convert_export(dest,dest/'cap.iqm',['--automatic-only'])
            assert code==0,err
            final=parse_embedded((dest/'cap.iqm').read_bytes())
            assert len(final['names'])==128 and final['automatic_count']==128

    context,rig,action,obj=build_scene(linked=2)
    doc,data,text=export_scene(context,root/'linked'/'cap.iqm',animspecs=action.name)
    auto=[m for m in doc['morphs'] if m['owner']=='Clip']
    assert len(auto)==1 and len(auto[0]['members'])==2,auto
    assert '1 required automatic controls, 127 manual slots available' in text,text

    context,rig,action,obj=build_scene(automatic=129)
    dest=root/'too-many'
    dest.mkdir(parents=True,exist_ok=True)
    iqm_path=dest/'cap.iqm'
    previous={dest/'morphs.json':b'previous json',dest/'morphs.bin':b'previous bin',
              iqm_path:b'previous iqm'}
    for path,payload in previous.items():
        path.write_bytes(payload)
    frame=context.scene.frame_current
    try:
        out=io.StringIO()
        with contextlib.redirect_stdout(out):
            exporter.exportIQM(context,str(iqm_path),usemods=True,usebbox=False,
                               animspecs=action.name)
        raise AssertionError('129 automatic controls accepted')
    except ValueError as exc:
        message=str(exc)
        assert 'More than 128' in message and '129' in message,message
        assert 'Auto000' in message and 'Auto128' in message,message
    assert all(path.read_bytes()==payload for path,payload in previous.items())
    assert context.scene.frame_current==frame

    manual=[(f'M{i:03d}','normal') for i in range(126)]
    manual += [('M126','tiny_normal'),('M127','tiny_subnormal'),('M128','empty')]
    context,rig,action,obj=build_scene(manual=manual)
    dest=root/'manual-trial'
    dest.mkdir(parents=True,exist_ok=True)
    doc,data,text=export_scene(context,dest/'trial.iqm',animspecs=None,useskel=False)
    assert '0 required automatic controls, 128 manual slots available' in text,text
    assert text.index('0 required automatic controls, 128 manual slots available') < text.index('Empty manual keys'),text
    assert doc['version']==1 and len(doc['morphs'])==129
    by_name={m['name']:m for m in doc['morphs']}
    assert set(by_name)=={name for name,_ in manual}
    assert by_name['M128']['targets']==[]
    for name,bits in [('M126',0x00800000),('M127',0x00000001)]:
        target=by_name[name]['targets'][0]
        start=target['position_offset_f32']*4
        words=struct.unpack_from(f'<{target["vertex_count"]*3}I',data,start)
        assert bits in words,(name,words)
    code,out,err=convert_export(dest,dest/'trial.iqm',
        ['--morphs',','.join(name for name,_ in manual)])
    assert code==0,err
    assert 'M128' in out and 'Skipped empty manual keys' in out,out
    final=parse_embedded((dest/'trial.iqm').read_bytes())
    names=final['names']
    assert len(names)==128 and 'M128' not in names and names[0]=='M000',names
    words={struct.unpack('<I',struct.pack('<f',v))[0]
           for _,_,pos,normal in final['records'] for v in (*pos,*normal)}
    assert 0x00800000 in words and 0x00000001 in words

    mixed=[(f'M{i:03d}','normal') for i in range(125)]
    mixed += [('M125','tiny_normal'),('M126','tiny_subnormal'),('M127','empty')]
    context,rig,action,obj=build_scene(linked=2,manual=mixed)
    dest=root/'mixed-trial'
    dest.mkdir(parents=True,exist_ok=True)
    doc,data,text=export_scene(context,dest/'mixed.iqm',animspecs=action.name)
    assert doc['version']==2
    auto=[m for m in doc['morphs'] if m['owner']=='Clip']
    manual_controls=[m for m in doc['morphs'] if m['owner']=='Manual']
    assert len(auto)==1 and len(auto[0]['members'])==2,auto
    assert len(manual_controls)==128,len(manual_controls)
    assert '1 required automatic controls, 127 manual slots available' in text,text
    code,out,err=convert_export(dest,dest/'mixed.iqm',
        ['--morphs',','.join(name for name,_ in mixed)])
    assert code==0,err
    assert 'M127' in out and 'Skipped empty manual keys' in out,out
    final=parse_embedded((dest/'mixed.iqm').read_bytes())
    assert final['automatic_count']==1
    names=final['names']
    assert len(names)==128 and 'M127' not in names and names[0]==auto[0]['name'],names
    words={struct.unpack('<I',struct.pack('<f',v))[0]
           for _,_,pos,normal in final['records'] for v in (*pos,*normal)}
    assert 0x00800000 in words and 0x00000001 in words

    context,rig,action,obj=build_scene(manual=[('Empty0','empty'),('Empty1','empty')])
    dest=root/'empty-trial'
    dest.mkdir(parents=True,exist_ok=True)
    doc,data,text=export_scene(context,dest/'empty.iqm',animspecs=None,useskel=False)
    assert doc['version']==1 and len(doc['morphs'])==2
    assert {m['name'] for m in doc['morphs']}=={'Empty0','Empty1'}
    assert all(m['targets']==[] for m in doc['morphs'])
    assert data==b''
    before=(dest/'empty.iqm').read_bytes()
    code,out,err=convert_export(dest,dest/'empty.iqm',[])
    assert code==0,err
    assert 'Empty0' in out and 'Empty1' in out,out
    after=(dest/'empty.iqm').read_bytes()
    assert after==before and convert.find_extension_payloads(after)==[]


if __name__=='__main__':
    exporter.register()
    try:
        with tempfile.TemporaryDirectory() as tmp:
            assert hasattr(bpy.ops.export,'iqm')
            if '--cast' in sys.argv:
                args=sys.argv[sys.argv.index('--cast')+1:]
                cast(Path(args[0]),Path(args[1]),args[2:] or ['Akane','Rei','Mari','Natsuki'])
            else:
                fixture(Path(tmp))
                library_fixture(Path(tmp))
    finally:
        exporter.unregister()
