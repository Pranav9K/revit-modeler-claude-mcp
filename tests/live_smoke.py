"""Destructive acceptance test for an open, disposable Revit 2024 project."""
import json
import math
from pathlib import Path
import subprocess
import sys
import uuid


if len(sys.argv) not in (3, 4) or (len(sys.argv) == 4 and sys.argv[3] not in ('--electrical', '--framing', '--view-filters')):
    raise SystemExit('Usage: py -3 tests/live_smoke.py "Open test project title" "Level 1" [--electrical | --framing | --view-filters]')
title, level = sys.argv[1:3]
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

def framing_smoke(context):
    doc = {'document_id': context['document_id']}
    types = call('get_structural_framing_types', doc)
    assert types, 'Load a curve-driven Structural Framing family in the disposable project.'
    reference = next(item for item in context['levels'] if item['name'] == level)
    z = reference['elevation_m']
    for role, start, end in [('Beam', [10, 10, z+3], [16, 10, z+4]),
                             ('Brace', [10, 14, z+3], [14, 14, z])]:
        args = {**doc, 'operation_id': op(), 'level': level, 'type_id': types[0]['id'],
                'start_m': start, 'end_m': end}
        if role == 'Beam':
            args['rotation_deg'] = 15
        tool = 'create_structural_' + role.lower()
        result = call(tool, args)
        assert result['committed'] and call(tool, args) == result
        placed = result['elements']
        assert placed['role'] == role and placed['type_id'] == args['type_id'] and placed['level_id'] == reference['id']
        assert abs(placed['length_m'] - math.dist(start, end)) < 0.0002
        assert any(math.dist(a, start) < 0.0001 and math.dist(b, end) < 0.0001
                   for a, b in ((placed['start_m'], placed['end_m']), (placed['end_m'], placed['start_m'])))
        if 'rotation_deg' in args:
            assert abs(math.remainder(placed['rotation_deg'] - args['rotation_deg'], 360)) < 0.0001
        element = call('get_element', {'elementId': int(placed['element_id'])})
        assert element['typeId'] == int(args['type_id'])
    print('Native beam and brace placement, section rotation, endpoint elevations and replay verified.')

def electrical_smoke(context):
    doc = {'document_id': context['document_id']}
    catalog = call('get_electrical_routing_catalog', doc)
    tray = next(t for t in catalog['cable_tray_types'] if t['with_fittings'])
    diameters = {s['standard']: s['trade_diameters_mm'] for s in catalog['conduit_standards']}
    conduit = next(t for t in catalog['conduit_types'] if t['with_fittings'] and diameters.get(t['standard']))
    tray_size = min(catalog['tray_sizes_mm'], key=lambda mm: abs(mm - 100))
    diameter = min(diameters[conduit['standard']], key=lambda mm: abs(mm - 25))
    z = next(l['elevation_m'] for l in context['levels'] if l['name'] == level) + 3
    for tool, type_id, sizes, end in [
            ('create_cable_tray_run', tray['id'], {'width_mm': tray_size, 'height_mm': tray_size}, [35, 5, z]),
            ('create_conduit_run', conduit['id'], {'diameter_mm': diameter}, [35, 0, z+5])]:
        offset = 5 if tool == 'create_conduit_run' else 0
        path = [[30, offset, z], [35, offset, z], [end[0], end[1] + offset, end[2]]]
        args = {**doc, **sizes, 'operation_id': op(), 'type_id': type_id, 'level': level, 'path_m': path}
        result = call(tool, args)
        assert result['committed'] and call(tool, args) == result
        receipt = result['elements']
        legs = receipt['segments']
        assert receipt['type_id'] == type_id and len(legs) == 2 and len(receipt['elbow_ids']) == 1
        for leg, endpoint in [(legs[0], path[0]), (legs[-1], path[-1])]:
            assert leg['length_m'] > 0 and min(math.dist(endpoint, leg[key]) for key in ('start_m', 'end_m')) < 1e-5
    print('Native cable tray and conduit runs, elbows, endpoints and replay verified.')


def filter_smoke(context):
    plan = next(v for v in context['floor_plans'] if v['name'] == level)
    view = {'document_id': context['document_id'], 'view_id': plan['id']}
    original = call('get_view_filters', view)
    assert not original['controlled_by_template'], 'Use a plan with editable V/G Overrides Filters.'
    suffix = op()[:8]
    filters = [
        {'name': 'Smoke wall background ' + suffix, 'categories': ['OST_Walls'],
         'settings': {'halftone': True, 'transparency': 65,
                      'projection_line': {'pattern_id': 'solid', 'weight': 2},
                      'surface_foreground': {'pattern_id': 'solid', 'color_rgb': [0, 121, 121], 'visible': True},
                      'cut_foreground': {'pattern_id': 'solid', 'color_rgb': [128, 128, 128], 'visible': True}}},
        {'name': 'Smoke cable ladders ' + suffix, 'categories': ['OST_CableTray', 'OST_CableTrayFitting'],
         'text_rule': {'parameter': 'comments', 'equals_any': ['LV', 'CC']},
         'settings': {'line_color_rgb': [255, 0, 255], 'visible': True, 'enabled': True}},
        {'name': 'Smoke fiber optic trays ' + suffix, 'categories': ['OST_CableTray', 'OST_CableTrayFitting'],
         'text_rule': {'parameter': 'comments', 'equals_any': ['FO']},
         'settings': {'line_color_rgb': [0, 0, 255], 'visible': True, 'enabled': True}}
    ]
    edit = {**view, 'operation_id': op(), 'filters': filters}
    result = call('set_view_filters', edit)
    rows = result['elements']['applied_filters']
    ids = [row['definition']['filter_id'] for row in rows]
    try:
        assert result['committed'] and call('set_view_filters', edit) == result
        assert rows[0]['halftone'] and not rows[0]['definition']['has_rules']
        graphics = rows[0]['graphics']
        assert graphics['transparency'] == 65 and graphics['projection_line']['weight'] == 2
        assert graphics['projection_line']['pattern_id'] == 'solid'
        assert graphics['surface_foreground']['color_rgb'] == [0, 121, 121]
        assert graphics['cut_foreground']['color_rgb'] == [128, 128, 128]
        assert set(rows[1]['definition']['text_rule']['equals_any']) == {'LV', 'CC'}
        assert rows[1]['projection_line_color_rgb'] == [255, 0, 255]
        assert rows[2]['cut_line_color_rgb'] == [0, 0, 255]
        assert call('get_view_filters', view)['applied_filters'] == original['applied_filters'] + rows
        same = call('set_view_filters', {**edit, 'operation_id': op()})
        assert same['elements']['applied_filters'] == rows
        rejected = rpc('tools/call', {'name': 'set_view_filters', 'arguments': {
            **view, 'operation_id': op(), 'filters': [
                {'filter_id': ids[0], 'settings': {'halftone': False}},
                {**filters[1], 'text_rule': {'parameter': 'comments', 'equals_any': ['different']}}]}})
        assert rejected.get('isError'), rejected
        assert call('get_view_filters', view)['applied_filters'] == original['applied_filters'] + rows
        cleared = call('set_view_filters', {**view, 'operation_id': op(), 'filters': [
            {'filter_id': ids[0], 'settings': {'transparency': 0}}]})['elements']['applied_filters'][0]
        assert cleared['graphics'] == {**graphics, 'transparency': 0}
        original_ids = [row['definition']['filter_id'] for row in original['applied_filters']]
        order = call('set_view_filter_order', {**view, 'operation_id': op(), 'filter_ids': original_ids + ids[::-1]})
        assert order['elements']['after'] == original_ids + ids[::-1]
        assert call('get_view_filters', view)['applied_filters'] == original['applied_filters'] + [rows[2], rows[1], cleared]
    finally:
        removed = call('remove_view_filters', {**view, 'operation_id': op(), 'filter_ids': ids})
        assert removed['elements']['removed_filter_ids'] == ids
    readback = call('get_view_filters', {**view, 'include_available_filters': True})
    assert readback['applied_filters'] == original['applied_filters']
    assert set(ids) <= {row['filter_id'] for row in readback['available_filters']}
    print('Native wall and tray filters, line and fill overrides, transparency reset, order, rollback and detachment verified.')


try:
    rpc('initialize',{'protocolVersion':'2025-11-25'})
    context = call('get_model_context',{})
    assert context['title'] == title and context['can_edit']
    assert any(item['name'] == level for item in context['levels'])
    level_row = next(item for item in context['levels'] if item['name'] == level)
    bound = {'document_id': context['document_id']}
    resolved = call('resolve_revit_target', {**bound, 'kind': 'level', 'name': level})
    assert resolved['status'] == 'resolved' and resolved['candidates'][0]['id'] == level_row['id']
    elevation = call('normalize_revit_dimensions', {**bound, 'quantity': '3 m above ' + level, 'target': 'elevation_m'})
    assert abs(elevation['value'] - (level_row['elevation_m'] + 3)) < 1e-7
    assert call('resolve_revit_target', {**bound, 'kind': 'level', 'name': op()})['status'] == 'not_found'
    if sys.argv[3:] == ['--electrical']:
        electrical_smoke(context)
        raise SystemExit(0)
    if sys.argv[3:] == ['--framing']:
        framing_smoke(context)
        raise SystemExit(0)
    if sys.argv[3:] == ['--view-filters']:
        filter_smoke(context)
        raise SystemExit(0)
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
    callout_args = {**view, 'operation_id': op(), 'note_style': 'tray_callout', 'note_xy_m': [22, 8],
                    'leader_end_xy_m': [24, 7], 'text': 'Tray A\nTray B\nTray C'}
    callout = call('create_text_note', callout_args)['elements']
    assert call('create_text_note', callout_args)['elements'] == callout
    rows = callout['text_note_ids']
    assert len(set(rows)) == 3 and callout['leader_note_id'] == rows[1]
    first, last = note_bounds(rows[0]), note_bounds(rows[-1])
    assert first['min_m'][1] > last['max_m'][1]
    assert all(abs(first[k][0] - last[k][0]) < 1e-4 for k in ('min_m', 'max_m'))
    support_note = call('create_text_note', {**view, 'operation_id': op(), 'note_style': 'support_label',
                        'anchor_element_id': rows[0], 'text': 'S44'})['elements']
    label = note_bounds(support_note['text_note_id'])
    assert label['max_m'][0] < first['min_m'][0] and abs(label['min_m'][1] - first['min_m'][1]) < 1e-4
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

    axis = {'document_id': base['document_id'], 'start_m': [20, 0, 0], 'end_m': [23, 0, 4]}
    member = {**axis, 'name': 'Sloped member', 'operation_id': op(), 'roll_deg': 90,
              'profile_m': [[-0.2, -0.1], [0.2, -0.1], [0.2, 0.1], [-0.2, 0.1]]}
    prism = call('create_prismatic_member', member)
    assert prism['committed'] and call('create_prismatic_member', member) == prism
    assert abs(prism['elements']['volume_m3'] - 0.4) < 1e-6
    bounds = call('measure_element', {'document_id': base['document_id'], 'element_id': prism['elements']['element_id']})
    for key, expected in [('min_m', [19.84, -0.1, -0.12]), ('max_m', [23.16, 0.1, 4.12])]:
        assert all(abs(a - b) < 1e-5 for a, b in zip(bounds[key], expected))
    for r0, r1 in [(0.2, 0.2), (0.2, 0.1), (0, 0.2), (0.2, 0)]:
        rounded = call('create_round_solid', {**axis, 'name': 'Round solid', 'operation_id': op(),
                       'start_radius_m': r0, 'end_radius_m': r1})
        expected = 5 * math.pi * (r0*r0 + r0*r1 + r1*r1) / 3
        assert rounded['committed'] and abs(rounded['elements']['volume_m3'] - expected) < 1e-5
    room_id = int(room['elements']['room_id'])
    room_query = {'category': 'Rooms', 'after_id': room_id - 1, 'limit': 1,
                  'parameter': 'Name', 'value': 'Modeler smoke test', 'parameters': ['Name']}
    result = call('query_elements', room_query)['rows'][0]
    assert result['id'] == room_id and result['level'] == level
    assert result['parameters']['Name'] == 'Modeler smoke test'
    absent = 'Modeler missing ' + op()
    assert not call('query_elements', {'category': 'Rooms', 'parameter': absent, 'is_empty': True})['rows']
    values = call('get_bulk_parameters', {'element_ids': [room_id, int(walls[0])], 'parameters': ['Name', absent]})
    assert [r['id'] for r in values] == [room_id, int(walls[0])]
    assert values[0]['parameters'] == result['parameters'] and absent not in values[1]['parameters']

    tag_id = int(tag['elements']['room_tag_id'])
    existing = call('get_view_tags', {'view_id': int(plan['id']), 'after_id': tag_id - 1, 'limit': 1})['rows'][0]
    assert existing['id'] == tag_id and existing['text'] and len(existing['head_xyz_m']) == 3
    assert existing['targets'] == [{'element_id': room_id}]

    x, y = result['xyz_m'][:2]
    grid_ids = call('create_grids', {'units': 'm', 'grids': [
        {'x1': x - 0.01, 'y1': y + 1, 'x2': x - 0.01, 'y2': y - 1},
        {'x1': x - 1, 'y1': y + 0.02, 'x2': x + 1, 'y2': y + 0.02}]})['elementIds']
    geometry = [g for g in call('get_grids', {}) if g['id'] in grid_ids]
    assert len(geometry) == 2 and all(g['kind'] == 'line' and len(g['end_xyz_m']) == 3 for g in geometry)
    location = call('get_element_grid_locations', {'element_ids': [room_id]})[0]
    offsets = {g['id']: g['offset_m'] for g in location['grids']}
    assert abs(offsets[grid_ids[0]] - 0.01) < 1e-7 and abs(offsets[grid_ids[1]] + 0.02) < 1e-7
    print('Parameter query, bulk read, grid offsets and view tag readback verified.')
    print('Revit room, view range, plan region listing, annotations, dimensions, extrusion and replay verified.')
finally:
    process.stdin.close()
    process.wait(timeout=5)
