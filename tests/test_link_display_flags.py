"""RVT Links checkbox contracts; native API limitation is deliberately explicit."""
import json
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from server import main as server

READ = 'get_link_display_flags'
WRITE = 'set_link_display_flags'
TARGET = {'document_id': 'doc', 'view_id': '12', 'link_instance_id': '45'}
EDIT = {**TARGET, 'operation_id': 'flags-1'}


class LinkDisplayFlagsTests(unittest.TestCase):
    def test_validation(self):
        self.assertEqual(server.validate(READ, TARGET), TARGET)
        for flags in ({'underlay': True}, {'underlay': False}, {'halftone': False},
                      {'underlay': True, 'halftone': False}):
            self.assertEqual(server.validate(WRITE, {**EDIT, **flags}), {**EDIT, **flags})
        for flags in ({}, {'underlay': 1}, {'halftone': 'false'}, {'underlay': None},
                      {'underlay': True, 'scope': 'type'}, {'underlay': True, 'link_instance_id': '0'}):
            with self.subTest(flags=flags), self.assertRaises(ValueError):
                server.validate(WRITE, {**EDIT, **flags})

    def test_discovery_and_prepare(self):
        for task, tool in [('read link underlay', READ), ('read link halftone', READ),
                           ('enable architectural link underlay', WRITE), ('change link halftone', WRITE)]:
            self.assertEqual(server.find_revit_tools(task)['matches'][0]['tool'], tool)
        self.assertNotIn(WRITE, [m['tool'] for m in server.find_revit_tools('link underlay', read_only=True)['matches']])
        prepared = server.prepare_revit_call(WRITE, {**EDIT, 'underlay': False})
        self.assertTrue(prepared['ready'])
        self.assertEqual(prepared['call']['arguments'], {**EDIT, 'underlay': False})
        self.assertFalse(server.prepare_revit_call(WRITE, EDIT)['ready'])
        missing = server.prepare_revit_call(READ, {'view_id': '12'})
        self.assertIn('get_current_view_elements', missing['lookup_tools'])

    def test_mcp_unknown_values_and_failure_are_not_success(self):
        request = {'jsonrpc': '2.0', 'id': 1, 'method': 'tools/call',
                   'params': {'name': READ, 'arguments': TARGET}}
        unknown = {'value': None, 'source': None, 'status': 'not_exposed_by_api'}
        snapshot = {'flags': {'underlay': unknown, 'halftone': unknown}}
        with patch.object(server, 'invoke_pipe', return_value=snapshot), patch.object(server, 'send') as send:
            server.handle(json.dumps(request))
            result = send.call_args.args[0]['result']
            self.assertEqual(json.loads(result['content'][0]['text']), snapshot)
        error = {'code': 'unsupported_capability', 'capability': 'link_display_flags',
                 'committed': False, 'changed': False, 'before': snapshot, 'after': snapshot}
        request['params'] = {'name': WRITE, 'arguments': {**EDIT, 'underlay': True, 'halftone': False}}
        with patch.object(server, 'invoke_pipe', side_effect=RuntimeError(json.dumps(error))) as pipe, \
             patch.object(server, 'send') as send:
            for _ in range(2):
                server.handle(json.dumps(request))
                result = send.call_args.args[0]['result']
                self.assertTrue(result['isError'])
                self.assertEqual(json.loads(result['content'][0]['text']), error)
            self.assertEqual(pipe.call_args_list[0], pipe.call_args_list[1])


if __name__ == '__main__':
    unittest.main()
