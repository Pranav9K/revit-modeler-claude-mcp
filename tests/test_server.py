import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import time
import unittest
from unittest.mock import MagicMock, patch

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('modeler_server', ROOT / 'server' / 'main.py')
server = importlib.util.module_from_spec(spec)
spec.loader.exec_module(server)


class ServerTests(unittest.TestCase):
    def test_catalog_and_validation(self):
        self.assertEqual(len(server.TOOLS), 71)
        self.assertEqual(len(server.BY_NAME), len(server.TOOLS))
        create = {'document_id':'doc','operation_id':'create-1','name':'Paint',
                  'color_rgb':[12,34,56],'transparency':0}
        self.assertEqual(server.validate('create_material',create),create)
        for change in ({'name':'Bad | name'},{'color_rgb':[256,0,0]},
                       {'transparency':101},{'color_rgb':[True,0,0]}):
            with self.assertRaises(ValueError):
                server.validate('create_material',{**create,**change})
        for name in ('create_wall','draw_wall'):
            with self.assertRaisesRegex(ValueError,'50 mm'):
                server.validate(name, {'document_id':'doc','operation_id':'wall','level':'Level 1',
                    'start_m':[0,0],'end_m':[0,0],'thickness_mm':200,'height_m':3})
        with self.assertRaisesRegex(ValueError,'intersect'):
            server.validate('create_extrusion',{'document_id':'doc','operation_id':'shape',
                'level':'Level 1','name':'X','profile_m':[[0,0],[1,1],[0,1],[1,0]],
                'base_offset_m':0,'height_m':2})
        self.assertEqual(server.validate('get_levels',{'units':'m'}),{'units':'m'})

    def test_structural_framing_contract(self):
        context = {'document_id': 'doc'}
        self.assertEqual(server.validate('get_structural_framing_types', context), context)
        member = {**context, 'operation_id': 'framing-1', 'level': 'Level 2', 'type_id': '302',
                  'start_m': [0, 0, 4], 'end_m': [6, 0, 5]}
        for tool in ('create_structural_beam', 'create_structural_brace'):
            self.assertEqual(server.validate(tool, member), member)
            rotated = {**member, 'rotation_deg': -30}
            self.assertEqual(server.validate(tool, rotated), rotated)
            for changes in ({'end_m': member['start_m']}, {'start_m': [0, 1]}, {'type_id': '0'},
                            {'type_id': 302}, {'end_m': [6, 0, float('inf')]}, {'rotation_deg': 361}):
                with self.subTest(tool=tool, changes=changes), self.assertRaises(ValueError):
                    server.validate(tool, {**member, **changes})

    def test_electrical_routing_contract(self):
        context = {'document_id': 'doc'}
        self.assertEqual(server.validate('get_electrical_routing_catalog', context), context)
        route = {**context, 'operation_id': 'run', 'level': 'Level 1', 'type_id': '123',
                 'path_m': [[0, 0, 3], [4, 0, 3], [4, 2, 3]]}
        tray = {**route, 'width_mm': 300, 'height_mm': 75}
        conduit = {**route, 'diameter_mm': 25, 'path_m': [[0, 0, 2], [0, 0, 5]]}
        self.assertEqual(server.validate('create_cable_tray_run', tray), tray)
        self.assertEqual(server.validate('create_conduit_run', conduit), conduit)
        for changes in [
                {'type_id': '0'}, {'width_mm': 0}, {'height_mm': -1}, {'diameter_mm': 32},
                {'path_m': [[0, 0], [1, 2]]}, {'path_m': [[0, 0, 0]] * 33},
                {'path_m': [[0, 0, 0], [0, 0.002, 0]]}, {'path_m': [[0, 0, 0], [0, 0, 0]]},
                {'path_m': [[0, 0, 0], [2, 1, 0], [4, 2, 0]]},
                {'path_m': [[0, 0, 0], [2, 1, 0], [0, 0, 0]]}]:
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                server.validate('create_cable_tray_run', {**tray, **changes})
        with self.assertRaises(ValueError):
            server.validate('create_conduit_run', {**conduit, 'diameter_mm': -1})

    def test_axial_solid_contract(self):
        axis = {'document_id': 'doc', 'operation_id': 'shape-1', 'name': 'Test',
                'start_m': [0, 0, 2], 'end_m': [3, 0, 6]}
        prism = {**axis, 'profile_m': [[0, 0], [0.2, 0], [0.2, 0.3], [0, 0.3]], 'roll_deg': 90}
        self.assertEqual(server.validate('create_prismatic_member', prism), prism)
        for start, end in [(0.2, 0.2), (0.2, 0.1), (0, 0.2), (0.2, 0)]:
            shape = {**axis, 'start_radius_m': start, 'end_radius_m': end}
            self.assertEqual(server.validate('create_round_solid', shape), shape)
        for tool, args in [
                ('create_prismatic_member', {**prism, 'start_m': axis['end_m']}),
                ('create_prismatic_member', {**prism, 'profile_m': [[0, 0], [1, 1], [0, 1], [1, 0]]}),
                ('create_prismatic_member', {**prism, 'end_m': [1, 2]}),
                ('create_prismatic_member', {**prism, 'roll_deg': float('nan')}),
                ('create_round_solid', {**shape, 'end_m': axis['start_m']}),
                ('create_round_solid', {**shape, 'start_radius_m': 0, 'end_radius_m': 0}),
                ('create_round_solid', {**shape, 'end_radius_m': -1})]:
            with self.subTest(tool=tool, args=args), self.assertRaises(ValueError):
                server.validate(tool, args)

    def test_inspection_contract(self):
        query = {'family': 'SUPPORT TYPE-4', 'parameter': 'SUPPORT_TAG', 'is_empty': True,
                 'parameters': ['Tray Height'], 'after_id': 123, 'limit': 200}
        for name, args in (
                ('query_elements', query),
                ('query_elements', {'parameter': 'SUPPORT_TAG', 'is_empty': False}),
                ('query_elements', {'parameter': 'SUPPORT_TAG', 'value': 'S44'}),
                ('get_bulk_parameters', {'element_ids': [123, 456], 'parameters': ['SUPPORT_TAG']}),
                ('get_element_grid_locations', {'element_ids': [123, 456]}),
                ('get_view_tags', {}), ('get_view_tags', {'view_id': 99, 'limit': 500})):
            self.assertTrue(server.BY_NAME[name]['annotations']['readOnlyHint'])
            self.assertEqual(server.validate(name, args), args)
        for name, args in (
                ('query_elements', {'parameter': 'Mark'}), ('query_elements', {'is_empty': True}),
                ('query_elements', {'value': 'S44'}), ('query_elements', {**query, 'value': ''}),
                ('query_elements', {**query, 'is_empty': 1}), ('query_elements', {**query, 'after_id': -1}),
                ('get_bulk_parameters', {'element_ids': [1], 'parameters': []}),
                ('get_bulk_parameters', {'element_ids': [1], 'parameters': ['  ']}),
                ('get_element_grid_locations', {'element_ids': [1] * 501}),
                ('get_view_tags', {'view_id': 0}), ('get_view_tags', {'limit': 501})):
            with self.subTest(tool=name, arguments=args), self.assertRaises(ValueError):
                server.validate(name, args)

    def test_linked_room_and_spot_elevation_contract(self):
        room_query = {'document_id': 'host', 'query': 'Control Protection',
                      'link_name_contains': 'ARC-400-0001'}
        self.assertEqual(server.validate('find_linked_rooms', room_query), room_query)
        linked_tag = {'document_id': 'host', 'operation_id': 'tag-1', 'view_id': '123',
                      'room_id': '456', 'link_instance_id': '789'}
        self.assertEqual(server.validate('create_room_tag', linked_tag), linked_tag)
        with self.assertRaises(ValueError):
            server.validate('create_room_tag', {**linked_tag, 'link_instance_id': '0'})
        point = {'document_id': 'host', 'view_id': '123', 'point_xy_m': [12.3, -0.4]}
        self.assertEqual(server.validate('find_spot_elevation_surfaces', point), point)
        expanded = {**point, 'include_linked_floors': True, 'search_loaded_links': True}
        self.assertEqual(server.validate('find_spot_elevation_surfaces', expanded), expanded)
        with self.assertRaises(ValueError):
            server.validate('find_spot_elevation_surfaces', {**expanded, 'search_loaded_links': 'true'})
        spot = {**point, 'operation_id': 'spot-1', 'element_id': '456',
                'link_instance_id': '789', 'surface_reference': 'floor-face-ref',
                'spot_elevation_type_id': '11214801', 'leader_end_xy_m': [12.3, -1.4]}
        self.assertEqual(server.validate('create_spot_elevation', spot), spot)
        legacy = {key: value for key, value in spot.items()
                  if key not in ('spot_elevation_type_id', 'leader_end_xy_m')}
        self.assertEqual(server.validate('create_spot_elevation', legacy), legacy)
        for key, value in (('link_instance_id', 789), ('point_xy_m', [1, 2, 3]),
                           ('surface_reference', ' '), ('operation_id', ''),
                           ('spot_elevation_type_id', '0'), ('leader_end_xy_m', [12.3])):
            with self.subTest(key=key), self.assertRaises(ValueError):
                server.validate('create_spot_elevation', {**spot, key: value})
        with self.assertRaisesRegex(ValueError, 'requires surface_reference'):
            server.validate('create_spot_elevation',
                            {key: value for key, value in spot.items() if key != 'surface_reference'})

    def test_annotation_tag_modes(self):
        placement = {'document_id': 'host', 'operation_id': 'tag-1',
                     'view_id': '123', 'tag_xy_m': [2, 3]}
        tag = {**placement, 'element_id': '456', 'link_instance_id': '789',
               'leader_anchor_xy_m': [1, 1], 'tag_type_id': '321'}
        auto_tag = {key: value for key, value in tag.items() if key != 'tag_xy_m'}
        symbol = {**placement, 'mode': 'annotation_symbol', 'tag_type_id': '321',
                  'text_parameter_name': 'Label', 'text': 'CCTV ROOM'}
        self.assertEqual(server.validate('create_annotation_tag', tag), tag)
        self.assertEqual(server.validate('create_annotation_tag', auto_tag), auto_tag)
        support = {**auto_tag, 'support_layout': True}
        del support['leader_anchor_xy_m']
        self.assertEqual(server.validate('create_annotation_tag', support), support)
        self.assertEqual(server.validate('create_annotation_tag', symbol), symbol)
        for args in (placement, {**tag, 'text': 'CCTV ROOM'}, {**symbol, 'support_layout': True},
                     {**placement, 'mode': 'annotation_symbol'},
                     {key: value for key, value in symbol.items() if key != 'tag_xy_m'},
                     {**symbol, 'element_id': '456'},
                     {**placement, 'mode': 'annotation_symbol', 'tag_type_id': '321', 'text': 'Label'}):
            with self.subTest(args=args), self.assertRaises(ValueError):
                server.validate('create_annotation_tag', args)

    def test_annotation_layout_contract(self):
        base = {'document_id': 'doc', 'view_id': '1', 'operation_id': 'layout'}
        note = {**base, 'text': 'Support', 'anchor_element_id': '2', 'link_instance_id': '3'}
        edit = {**base, 'annotation_ids': ['5', '6'], 'text_size_mm': 3, 'min_text_size_mm': 2}
        symbol = {**base, 'mode': 'annotation_symbol', 'tag_type_id': '4',
                  'anchor_element_id': '2', 'link_instance_id': '3', 'fallback_type_id': '8'}
        valid = [('create_text_note', note), ('create_annotation_tag', symbol),
                 ('layout_annotations', {**base, 'annotation_ids': ['5'], 'support_layout': True}),
                 ('layout_annotations', edit), ('annotate_element_dimensions', {**base, 'element_id': '2'}),
                 ('get_annotation_size_options', {'document_id': 'doc', 'view_id': '1', 'annotation_id': '5'}),
                 ('layout_annotations', {**base, 'annotation_ids': ['5'], 'annotation_type_id': '8'}),
                 ('create_text_note', {**base, 'text': 'Exact', 'note_xy_m': [1, 2], 'text_size_mm': 1.5})]
        for name, args in valid:
            self.assertEqual(server.validate(name, args), args)
        invalid = [('layout_annotations', {**edit, 'annotation_ids': []}),
                   ('layout_annotations', {**edit, 'annotation_ids': ['5'] * 51}),
                   ('layout_annotations', {**edit, 'placement': 'exact'}),
                   ('layout_annotations', {**edit, 'min_text_size_mm': 4}),
                   ('layout_annotations', {**edit, 'annotation_type_id': '5'}),
                   ('create_text_note', {**note, 'note_xy_m': [1, 2]}),
                   ('create_text_note', {**note, 'text_size_mm': 0}),
                   ('create_text_note', {**base, 'text': 'No anchor'}),
                   ('create_annotation_tag', {**symbol, 'element_id': '2'})]
        for name, args in invalid:
            with self.subTest(name=name, args=args), self.assertRaises(ValueError):
                server.validate(name, args)

    def test_text_note_styles(self):
        base = {'document_id': 'doc', 'view_id': '1', 'operation_id': 'note', 'text': 'Tray A\r\nTray B'}
        for fields in [
            {'note_style': 'support_label', 'anchor_element_id': '2', 'link_instance_id': '3'},
            {'note_style': 'plain', 'anchor_element_id': '2'},
            {'note_style': 'tray_callout', 'anchor_element_id': '2', 'note_xy_m': [4, 5]},
            {'note_style': 'tray_callout', 'anchor_element_id': '2', 'link_instance_id': '3'},
            {'leader_end_xy_m': [4, 5], 'text_size_mm': 3, 'min_text_size_mm': 2},
            {'leader_end_xy_m': [4, 5], 'note_xy_m': [1, 5]},
        ]:
            args = {**base, **fields}
            self.assertEqual(server.validate('create_text_note', args), args)
        for fields in [
            {'note_style': 'tray_callout', 'note_xy_m': [4, 5]},
            {'note_style': 'support_label', 'leader_end_xy_m': [4, 5]},
            {'note_style': 'plain', 'anchor_element_id': '2', 'note_xy_m': [4, 5]},
            {'leader_end_xy_m': [4, 5], 'text': 'A\r\n\r\nB'},
        ]:
            with self.subTest(fields=fields), self.assertRaises(ValueError):
                server.validate('create_text_note', {**base, **fields})

    @unittest.skipUnless(os.name == 'nt', 'Windows C# compiler')
    def test_label_footprint_search(self):
        compiler = Path(os.environ['WINDIR'])/'Microsoft.NET'/'Framework64'/'v4.0.30319'/'csc.exe'
        with tempfile.TemporaryDirectory() as directory:
            exe = Path(directory)/'LayoutFixture.exe'
            subprocess.run([str(compiler), '/nologo', '/out:'+str(exe),
                str(ROOT/'addin'/'LabelFootprint.cs'), str(ROOT/'tests'/'LabelLayoutFixture.cs')], check=True)
            subprocess.run([str(exe)], check=True)

    def test_view_range_validation(self):
        view = {'document_id': 'host', 'view_id': '123'}
        self.assertEqual(server.validate('get_view_range', view), view)
        self.assertEqual(server.validate('get_plan_regions', view), view)
        edit = {**view, 'operation_id': 'range-1', 'range': {
            'cut_plane': {'level_id': 'associated', 'offset_m': 1.2}}}
        self.assertEqual(server.validate('set_view_range', edit), edit)
        # Offsets on different levels do not establish plane ordering. Revit checks elevations.
        different_levels = {**edit, 'range': {
            'top': {'level_id': '456', 'offset_m': -0.5},
            'cut_plane': {'level_id': '123', 'offset_m': 1.2},
            'bottom': {'level_id': 'below', 'offset_m': 0},
            'view_depth': {'level_id': 'unlimited', 'offset_m': 0}}}
        self.assertEqual(server.validate('set_view_range', different_levels), different_levels)
        reordered = {**different_levels, 'range': {
            name: dict(reversed(list(plane.items())))
            for name, plane in reversed(list(different_levels['range'].items()))}}
        self.assertEqual(json.dumps(server.validate('set_view_range', reordered)),
                         json.dumps(server.validate('set_view_range', different_levels)))
        for changes in ({}, {'unknown_plane': {'level_id': '123', 'offset_m': 0}},
                        {'top': {'level_id': '123'}},
                        {'top': {'level_id': '0', 'offset_m': 0}},
                        {'top': {'level_id': 123, 'offset_m': 0}},
                        {'top': {'level_id': 'associated', 'offset_m': float('nan')}},
                        {'top': {'level_id': 'associated', 'offset_m': True}},
                        {'top': {'level_id': 'unlimited', 'offset_m': 1}},
                        {'cut_plane': {'level_id': 'unlimited', 'offset_m': 0}}):
            with self.subTest(changes=changes), self.assertRaises(ValueError):
                server.validate('set_view_range', {**edit, 'range': changes})

    def test_plan_region_editor_validation(self):
        create = {'document_id': 'host', 'view_id': '123', 'operation_id': 'region-1',
                  'action': 'create'}
        edit = {**create, 'action': 'edit', 'region_id': '456'}
        self.assertEqual(server.validate('open_plan_region_editor', create), create)
        self.assertEqual(server.validate('open_plan_region_editor', edit), edit)
        for invalid in ({**create, 'region_id': '456'},
                        {key: value for key, value in edit.items() if key != 'region_id'},
                        {**edit, 'region_id': '0'}, {**edit, 'action': 'resize'},
                        {**edit, 'view_id': '0'}, {**edit, 'operation_id': ''}):
            with self.subTest(arguments=invalid), self.assertRaises(ValueError):
                server.validate('open_plan_region_editor', invalid)

    def test_stdio_catalog(self):
        client = subprocess.Popen([os.sys.executable,str(ROOT/'server'/'main.py')],
            stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,encoding='utf-8')
        stderr_text = ''
        try:
            def rpc(method,params=None):
                client.stdin.write(json.dumps({'jsonrpc':'2.0','method':method,'params':params or {},'id':1})+'\n')
                client.stdin.flush()
                return json.loads(client.stdout.readline())
            initialized = rpc('initialize',{'protocolVersion':'2025-06-18'})['result']
            self.assertEqual(initialized['protocolVersion'],'2025-06-18')
            manifest = json.loads((ROOT/'desktop-extension'/'manifest.json').read_text(encoding='utf-8'))
            self.assertEqual(initialized['serverInfo']['version'],manifest['version'])
            fallback = rpc('initialize', {'protocolVersion': []})['result']['protocolVersion']
            self.assertIn(fallback, server.VERSIONS)
            invalid = rpc('tools/call', {'name': 'ping', 'arguments': []})
            self.assertIn('must be an object', invalid['result']['content'][0]['text'])
            self.assertEqual(rpc('tools/list')['result']['tools'], server.TOOLS)
            invalid_range = rpc('tools/call', {'name': 'set_view_range', 'arguments': {
                'document_id': 'host', 'view_id': '123', 'operation_id': 'range-1', 'range': {}}})
            self.assertTrue(invalid_range['result']['isError'])
            self.assertIn('requires at least one field', invalid_range['result']['content'][0]['text'])
            error = rpc('tools/call',{'name':'create_material','arguments':{
                'document_id':'doc','operation_id':'x','name':'Bad | name','color_rgb':[0,0,0],'transparency':0}})
            self.assertTrue(error['result']['isError'])
        finally:
            client.stdin.close()
            client.wait(timeout=5)
            stderr_text = client.stderr.read()
            client.stdout.close()
            client.stderr.close()
        self.assertEqual(client.returncode,0,stderr_text)

    def test_stdio_unicode_with_windows_legacy_encoding(self):
        # The escaped ID exercises output independently of input decoding.
        messages = [
            {'jsonrpc': '2.0', 'id': '\u2205100', 'method': 'ping'},
            {'jsonrpc': '2.0', 'id': '\u040d', 'method': 'ping'},
            {'jsonrpc': '2.0', 'id': 2, 'method': 'ping'},
        ]
        payload = '\n'.join(json.dumps(message, ensure_ascii=(index == 0))
                            for index, message in enumerate(messages)) + '\n'
        reply = subprocess.run([os.sys.executable, str(ROOT / 'server' / 'main.py')],
            input=payload.encode('utf-8'), capture_output=True, timeout=5,
            env={**os.environ, 'PYTHONIOENCODING': 'cp1252', 'PYTHONUTF8': '0'})
        self.assertEqual(reply.returncode, 0, reply.stderr.decode(errors='replace'))
        replies = [json.loads(line) for line in reply.stdout.decode('utf-8').splitlines()]
        self.assertEqual([message['id'] for message in replies], ['\u2205100', '\u040d', 2])

    def test_pipe_retries_only_before_sending(self):
        # The same Windows error can occur while connecting or after Revit received an edit.
        connection = MagicMock()
        pipe = connection.__enter__.return_value
        pipe.read.side_effect = OSError(22, 'connection lost')
        with patch('builtins.open', side_effect=[OSError(22, 'busy'), connection]) as connect, \
             patch.object(server.time, 'sleep') as delay:
            with self.assertRaisesRegex(RuntimeError, 'outcome may be unknown'):
                server.invoke_pipe('create_walls', {'walls': []})
        self.assertEqual(connect.call_count, 2)
        delay.assert_called_once()
        pipe.write.assert_called_once()

    @unittest.skipUnless(os.name == 'nt','Windows named pipe fixture')
    def test_real_pipe(self):
        windir = Path(os.environ['WINDIR'])
        compiler = windir/'Microsoft.NET'/'Framework64'/'v4.0.30319'/'csc.exe'
        with tempfile.TemporaryDirectory() as directory:
            exe = Path(directory)/'Fixture.exe'
            subprocess.run([str(compiler),'/nologo','/reference:System.Web.Extensions.dll',
                '/out:'+str(exe),str(ROOT/'tests'/'PipeFixture.cs'),str(ROOT/'addin'/'LocalPipe.cs')],check=True)
            name = 'RevitModeler.python.test.'+str(os.getpid())
            fixture = subprocess.Popen([str(exe),name],stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.PIPE,text=True)
            try:
                self.assertEqual(fixture.stdout.readline().strip(),'ready')
                old = os.environ.get('REVIT_MODELER_PIPE')
                os.environ['REVIT_MODELER_PIPE'] = name
                try:
                    args = {'document_id':'doc','operation_id':'test','name':'Paint','color_rgb':[1,2,3],'transparency':0}
                    self.assertEqual(server.invoke_pipe('create_material',args),{'tool':'create_material','received':args})
                    self.assertEqual(server.invoke_pipe('get_levels',{'units':'m'}),
                                     {'tool':'get_levels','received':{'units':'m'}})
                    range_edit = server.validate('set_view_range', {
                        'document_id': 'host', 'view_id': '123', 'operation_id': 'range-1',
                        'range': {'cut_plane': {'level_id': 'associated', 'offset_m': 1.2}}})
                    self.assertEqual(server.invoke_pipe('set_view_range', range_edit),
                                     {'tool': 'set_view_range', 'received': range_edit})
                    with self.assertRaisesRegex(RuntimeError,'Fixture rejected'):
                        server.invoke_pipe('reshape_extrusion',{})
                    # A client can stop mid-frame while Revit is busy. The next
                    # request must still reach a fresh pipe instance.
                    path = r'\\.\pipe' + '\\' + name
                    for attempt in range(20):
                        try:
                            client = open(path, 'r+b', buffering=0)
                            break
                        except OSError:
                            if attempt == 19:
                                raise
                            time.sleep(.05)
                    with client:
                        client.write(b'{"tool":')
                        time.sleep(5.25)
                    self.assertEqual(server.invoke_pipe('get_levels',{'units':'m'}),
                                     {'tool':'get_levels','received':{'units':'m'}})
                finally:
                    if old is None: os.environ.pop('REVIT_MODELER_PIPE',None)
                    else: os.environ['REVIT_MODELER_PIPE']=old
            finally:
                fixture.stdin.write('\n')
                fixture.stdin.flush()
                fixture.wait(timeout=5)
                fixture.stdin.close()
                fixture.stdout.close()
                fixture.stderr.close()


if __name__ == '__main__':
    unittest.main()
