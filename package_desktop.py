"""Package the local Python MCP server for Claude Desktop's extension installer."""

import argparse
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parent
STARTER_TOOLS = {
    "resolve_revit_target", "normalize_revit_dimensions",
    "find_revit_tools", "prepare_revit_call", "get_model_context", "get_selected_elements",
    "query_elements", "get_bulk_parameters", "get_view_tags", "measure_element",
    "create_wall", "create_rectangular_room", "create_text_note", "create_round_solid",
}
CONTENTS = {
    "manifest.json": ROOT / "desktop-extension" / "manifest.json",
    "server/main.py": ROOT / "server" / "main.py",
    "server/engineering.py": ROOT / "server" / "engineering.py",
    "server/tool-catalog.json": ROOT / "server" / "tool-catalog.json",
}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--starter', action='store_true', help='Build a smaller catalog for limited-context clients.')
    starter = parser.parse_args().starter
    manifest = json.loads(CONTENTS["manifest.json"].read_text(encoding="utf-8"))
    entry_point = manifest["server"]["entry_point"]
    if entry_point not in CONTENTS:
        raise ValueError(f"Extension entry point is not packaged: {entry_point}")
    catalog = json.loads(CONTENTS["server/tool-catalog.json"].read_text(encoding="utf-8"))
    if not catalog or len({tool["name"] for tool in catalog}) != len(catalog):
        raise ValueError("The packaged catalog must contain unique tool names.")
    if starter:
        catalog = [tool for tool in catalog if tool['name'] in STARTER_TOOLS]
        if len(catalog) != len(STARTER_TOOLS):
            raise ValueError('A starter tool is missing from the catalog.')
        manifest.update(name='revit-modeler-starter', display_name='Revit Modeler Starter')
    filename = "RevitModeler-Starter-ClaudeDesktop.mcpb" if starter else "RevitModeler-ClaudeDesktop.mcpb"
    output = ROOT / "build" / filename
    output.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(output, "w", ZIP_DEFLATED) as bundle:
        bundle.writestr("manifest.json", json.dumps(manifest, ensure_ascii=False, indent=2))
        bundle.writestr("server/tool-catalog.json", json.dumps(catalog, ensure_ascii=False, indent=2))
        bundle.write(CONTENTS[entry_point], entry_point)
        bundle.write(CONTENTS["server/engineering.py"], "server/engineering.py")
    with ZipFile(output) as bundle:
        if bundle.testzip() is not None or set(bundle.namelist()) != set(CONTENTS):
            raise ValueError("The desktop extension archive failed verification.")
        with TemporaryDirectory(prefix="revit-modeler-mcpb-") as directory:
            bundle.extractall(directory)
            mcp_config = manifest["server"]["mcp_config"]
            command = mcp_config["command"]
            args = [value.replace("${__dirname}", directory) for value in mcp_config["args"]]
            requests = (
                '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25"}}\n'
                '{"jsonrpc":"2.0","id":2,"method":"tools/list"}\n'
            )
            completed = subprocess.run(
                [command, *args], input=requests, capture_output=True,
                encoding="utf-8", timeout=10, check=True,
            )
            replies = [json.loads(line) for line in completed.stdout.splitlines()]
            if (len(replies) != 2 or replies[0].get("id") != 1 or
                    replies[1].get("id") != 2 or
                    replies[0]["result"]["serverInfo"]["version"] != manifest["version"] or
                    replies[1]["result"]["tools"] != catalog):
                raise ValueError("The packaged MCP server did not advertise the expected catalog.")
    print(f"Packaged {output} with {len(catalog)} tools.")


if __name__ == "__main__":
    main()
