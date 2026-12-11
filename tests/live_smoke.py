"""Destructive acceptance test for an open, disposable Revit 2024 project."""
import json
from pathlib import Path
import subprocess
import sys
import uuid


if len(sys.argv) != 3:
    raise SystemExit('Usage: py -3 tests/live_smoke.py "Open test project title" "Level 1"')
title, level = sys.argv[1:]
process = subprocess.Popen([sys.executable, str(Path(__file__).resolve().parents[1] / 'server' / 'main.py')],
    stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding='utf-8')
counter = 0
def rpc(method, params=None):
    global counter
    counter += 1
    process.stdin.write(json.dumps({'jsonrpc':'2.0','id':counter,'method':method,'params':params or {}})+'\n')
    process.stdin.flush()
    reply = json.loads(process.stdout.readline())
    assert reply['id'] == counter and 'error' not in reply, reply
    return reply['result']

def call(name, args):
    reply = rpc('tools/call',{'name':name,'arguments':args})
    assert not reply.get('isError'), reply['content'][0]['text']
    return json.loads(reply['content'][0]['text'])

def op():
    return str(uuid.uuid4())

try:
    rpc('initialize',{'protocolVersion':'2025-11-25'})
    context = call('get_model_context',{})
    assert context['title'] == title and context['can_edit']
    assert any(item['name'] == level for item in context['levels'])
    base = {'document_id':context['document_id'],'level':level}
    room_args = {**base,'operation_id':op(),'origin_m':[0,0],'width_m':5,'depth_m':4,
                 'thickness_mm':200,'height_m':3,'name':'Modeler smoke test'}
    room = call('create_rectangular_room',room_args)
    assert room['committed'] and len(set(room['elements']['wall_ids'])) == 4
    assert call('create_rectangular_room',room_args) == room
    plan = next(v for v in context['floor_plans'] if v['name'] == level)
    switched = call('activate_view',{'document_id':base['document_id'],'operation_id':op(),'view_id':plan['id']})
    assert switched['active_view_id'] == plan['id']
    view = {'document_id':base['document_id'],'view_id':plan['id']}
    original_range = call('get_view_range', view)['range']
    try:
        range_args = {**view, 'operation_id': op(), 'range': {
            'top': {'level_id': 'associated', 'offset_m': 3},
            'cut_plane': {'level_id': 'associated', 'offset_m': 1.2},
            'bottom': {'level_id': 'associated', 'offset_m': 0},
            'view_depth': {'level_id': 'associated', 'offset_m': -1}}}
        changed_range = call('set_view_range', range_args)
        assert changed_range['committed']
        assert call('set_view_range', range_args) == changed_range
        partial = call('set_view_range', {**view, 'operation_id': op(), 'range': {
            'cut_plane': {'level_id': 'associated', 'offset_m': 1.3}}})
        assert abs(partial['elements']['after']['cut_plane']['offset_m'] - 1.3) < 1e-8
        for plane_name in ('top', 'bottom', 'view_depth'):
            assert partial['elements']['after'][plane_name] == changed_range['elements']['after'][plane_name]
        invalid = rpc('tools/call', {'name': 'set_view_range', 'arguments': {
            **view, 'operation_id': op(), 'range': {
                'bottom': {'level_id': 'associated', 'offset_m': 4}}}})
        assert invalid.get('isError'), invalid
        assert call('get_view_range', view)['range'] == partial['elements']['after']
        regions = call('get_plan_regions', view)
        assert regions['range_access'] == 'revit_ui' and regions['boundary_access'] == 'revit_ui'
    finally:
        restore_range = {name: {key: plane[key] for key in ('level_id', 'offset_m')}
                         for name, plane in original_range.items()}
        call('set_view_range', {**view, 'operation_id': op(), 'range': restore_range})
    assert call('get_view_range', view)['range'] == original_range
    labels = call('label_room_areas',{**view,'operation_id':op()})
    assert any(label['room_id'] == room['elements']['room_id'] for label in labels['elements']['labels'])
    note = call('create_text_note',{**view,'operation_id':op(),'note_xy_m':[6,2],'text':'Modeler smoke test note'})
    assert note['elements']['text_note_id']
    note_id = note['elements']['text_note_id']
    assert all(
        abs(a-b) < 1e-7 for a,b in zip(note['elements']['layout']['position_xy_m'], [6,2]))
    auto_args = {**view, 'operation_id': op(), 'anchor_element_id': note_id,
                 'text': 'Second note', 'text_size_mm': 2.5}
    second = call('create_text_note', auto_args)
    assert call('create_text_note', auto_args) == second
    second_id = second['elements']['text_note_id']
    def note_bounds(id_):
        return call('measure_element', {'document_id': base['document_id'], 'element_id': id_})
    def separate(a, b):
        return any(a['max_m'][i] < b['min_m'][i] or b['max_m'][i] < a['min_m'][i] for i in (0,1))
    original_note = note_bounds(note_id)
    assert separate(original_note, note_bounds(second_id))
    original_style = call('get_annotation_size_options', {**view, 'annotation_id': note_id})
    for height in (3.5, 1.5):
        resized = call('layout_annotations', {**view, 'operation_id': op(), 'annotation_ids': [second_id],
                                              'text_size_mm': height})
        assert resized['committed'] and not resized['elements']['skipped']
        readback = call('get_annotation_size_options', {**view, 'annotation_id': second_id})
        assert abs(readback['text_size_mm'] - height) < 1e-7
        assert separate(original_note, note_bounds(second_id))
        assert call('get_annotation_size_options', {**view, 'annotation_id': note_id}) == original_style
    tag = call('create_room_tag',{**view,'operation_id':op(),'room_id':room['elements']['room_id']})
    assert tag['elements']['room_tag_id']
    area_note = next(label for label in labels['elements']['labels'] if label['room_id'] == room['elements']['room_id'])
    assert separate(note_bounds(area_note['text_note_id']), note_bounds(tag['elements']['room_tag_id']))
    walls = room['elements']['wall_ids']
    for ids, start, end, expected in [([walls[3],walls[1]],[-1,2],[6,2],5),
                                      ([walls[0],walls[2]],[2,-1],[2,5],4)]:
        marked = call('create_wall_dimension',{**view,'operation_id':op(),'wall_ids':ids,
            'baseline_start_m':start,'baseline_end_m':end,'face_mode':'closest'})
        assert abs(marked['elements']['measured_m']-expected)<1e-4
    geometry = {**base,'profile_m':[[8,0],[10,0],[10,1],[8,1]],'base_offset_m':0,'height_m':1}
    created = call('create_extrusion',{**geometry,'operation_id':op(),'name':'Modeler test solid'})
    assert abs(created['elements']['volume_m3']-2)<1e-5
    changed = call('reshape_extrusion',{**geometry,'height_m':2,'operation_id':op(),
        'element_id':created['elements']['element_id']})
    assert changed['elements']['element_id']==created['elements']['element_id']
    assert abs(changed['elements']['volume_m3']-4)<1e-5
    print('Revit room, view range, plan region listing, annotations, dimensions, extrusion and replay verified.')
finally:
    process.stdin.close()
    process.wait(timeout=5)
