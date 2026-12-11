"""Package the local Python MCP server for Claude Desktop's extension installer."""

import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory
from zipfile import ZIP_DEFLATED, ZipFile


ROOT = Path(__file__).resolve().parent
OUTPUT = ROOT / "build" / "RevitModeler-ClaudeDesktop.mcpb"
CONTENTS = {
    "manifest.json": ROOT / "desktop-extension" / "manifest.json",
    "server/main.py": ROOT / "server" / "main.py",
    "server/tool-catalog.json": ROOT / "server" / "tool-catalog.json",
}


def main():
    manifest = json.loads(CONTENTS["manifest.json"].read_text(encoding="utf-8"))
    entry_point = manifest["server"]["entry_point"]
    if entry_point not in CONTENTS:
        raise ValueError(f"Extension entry point is not packaged: {entry_point}")
    catalog = json.loads(CONTENTS["server/tool-catalog.json"].read_text(encoding="utf-8"))
    if not catalog or len({tool["name"] for tool in catalog}) != len(catalog):
        raise ValueError("The packaged catalog must contain unique tool names.")
    OUTPUT.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(OUTPUT, "w", ZIP_DEFLATED) as bundle:
        for relative_path, source in CONTENTS.items():
            bundle.write(source, relative_path)
    with ZipFile(OUTPUT) as bundle:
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
    print(f"Packaged {OUTPUT} with {len(catalog)} tools.")


if __name__ == "__main__":
    main()
