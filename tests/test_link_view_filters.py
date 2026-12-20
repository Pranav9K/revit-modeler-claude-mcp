"""Contract tests, production command fixture, and installed SDK metadata check."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from server import main as server

TOOL = 'set_link_view_filters_by_host_view'
ARGS = {'document_id': 'doc', 'view_id': '12', 'link_instance_id': '45', 'operation_id': 'retry-1'}


class LinkViewFilterTests(unittest.TestCase):
    def test_validation_and_discovery(self):
        self.assertEqual(server.validate(TOOL, ARGS), ARGS)
        for key, value in [('document_id', ''), ('view_id', '0'), ('view_id', 12),
                           ('link_instance_id', '-1'), ('link_instance_id', 'not-an-id'), ('operation_id', '')]:
            with self.subTest(key=key, value=value), self.assertRaises(ValueError):
                server.validate(TOOL, {**ARGS, key: value})
        with self.assertRaises(ValueError):
            server.validate(TOOL, {**ARGS, 'change_entire_display': True})
        for task in (TOOL, 'change only link view filters', 'preserve custom link settings',
                     'make the architectural link use host view filters'):
            self.assertEqual(server.find_revit_tools(task)['matches'][0]['tool'], TOOL)
        self.assertNotIn(TOOL, [t['tool'] for t in server.find_revit_tools(TOOL, read_only=True)['matches']])

    def test_prepare_named_view_and_retry(self):
        resolution = {'document_id': 'doc', 'project': 'Project', 'status': 'resolved',
                      'candidates': [{'id': '12', 'name': 'FIRST FLOOR PLAN'}]}
        with patch.object(server, 'invoke_pipe', return_value=resolution) as pipe:
            prepared = server.prepare_revit_call(TOOL, {**ARGS, 'view_id': {'name': 'FIRST FLOOR PLAN'}})
        self.assertTrue(prepared['ready'])
        self.assertEqual(prepared['call']['arguments'], ARGS)
        pipe.assert_called_once_with('resolve_revit_target',
            {'document_id': 'doc', 'kind': 'view', 'name': 'FIRST FLOOR PLAN'})
        # Retrying preparation cannot replace an existing operation ID.
        self.assertEqual(server.prepare_revit_call(TOOL, ARGS)['call'], prepared['call'])
        partial = server.prepare_revit_call(TOOL, {'view_id': '12'})
        self.assertIn('link_instance_id', partial['missing'])
        self.assertIn('get_current_view_elements', partial['lookup_tools'])
        with patch.object(server, 'invoke_pipe', return_value={'document_id': 'doc', 'title': 'Project'}):
            automatic = server.prepare_revit_call(TOOL, {'view_id': '12', 'link_instance_id': '45'})
        self.assertTrue(automatic['call']['arguments']['operation_id'])
        self.assertEqual(automatic['call']['arguments']['document_id'], 'doc')

    def test_receipt_and_unsupported_error_transport(self):
        receipt = {'document_id': 'doc', 'operation_id': 'retry-1', 'committed': True,
                   'elements': {'view_id': '12', 'link_instance_id': '45', 'changed': False}}
        request = json.dumps({'jsonrpc': '2.0', 'id': 1, 'method': 'tools/call',
                              'params': {'name': TOOL, 'arguments': ARGS}})
        with patch.object(server, 'invoke_pipe', return_value=receipt) as pipe, patch.object(server, 'send') as send:
            for _ in range(2):
                server.handle(request)
                self.assertEqual(json.loads(send.call_args.args[0]['result']['content'][0]['text']), receipt)
            self.assertEqual([c.args for c in pipe.call_args_list], [(TOOL, ARGS), (TOOL, ARGS)])
        error = {'code': 'unsupported_capability', 'capability': 'link_view_filters_inheritance',
                 'committed': False, 'changed': False}
        with patch.object(server, 'invoke_pipe', side_effect=RuntimeError(json.dumps(error))), \
             patch.object(server, 'send') as send:
            server.handle(request)
            result = send.call_args.args[0]['result']
        self.assertTrue(result['isError'])
        self.assertEqual(json.loads(result['content'][0]['text']), error)

    @unittest.skipUnless(os.name == 'nt', 'Requires Windows .NET Framework compiler')
    def test_production_command_with_api_double(self):
        compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        with tempfile.TemporaryDirectory() as folder:
            exe = Path(folder) / 'LinkViewFiltersFixture.exe'
            subprocess.run([str(compiler), '/nologo', '/platform:x64', '/reference:System.Web.Extensions.dll',
                '/out:' + str(exe), str(ROOT / 'tests/LinkViewFiltersFixture.cs'),
                str(ROOT / 'addin/ViewLinkDisplayCommands.cs')], check=True, capture_output=True, text=True)
            result = subprocess.run([str(exe)], capture_output=True, text=True, timeout=30)
            self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
            self.assertIn('Passed:', result.stdout)

    @unittest.skipUnless(os.name == 'nt', 'Requires installed Revit 2024 SDK and .NET Framework')
    def test_installed_revit_2024_api_metadata(self):
        api = Path(os.environ.get('REVIT_2024_DIR', r'C:\Program Files\Autodesk\Revit 2024')) / 'RevitAPI.dll'
        if not api.exists():
            self.skipTest('Revit 2024 API assembly is not installed')
        compiler = Path(os.environ['WINDIR']) / 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
        with tempfile.TemporaryDirectory() as folder:
            exe = Path(folder) / 'RevitLinkApiProbe.exe'
            subprocess.run([str(compiler), '/nologo', '/platform:x64', '/reference:System.Web.Extensions.dll',
                '/out:' + str(exe), str(ROOT / 'tests/RevitLinkApiProbe.cs')], check=True, capture_output=True)
            result = subprocess.run([str(exe), str(api)], check=True, capture_output=True, text=True, timeout=30)
        metadata = json.loads(result.stdout)
        self.assertTrue(metadata['file_version'].startswith('24.'))
        self.assertNotIn('ViewFilterType', metadata['properties'])
        self.assertEqual(metadata['link_flag_members'], [])
        self.assertEqual(set(metadata['properties']), {'LinkVisibilityType', 'LinkedViewId', 'IsValidObject'})
        print('Installed Revit link API metadata:', result.stdout.strip())


if __name__ == '__main__':
    unittest.main()
