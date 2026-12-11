# Use Revit Modeler from Claude Desktop or Codex

Install the Revit 2024 add-in once, using the instructions in [README.md](README.md). Run Claude Desktop or Codex in the ChatGPT desktop app on the same Windows PC and under the same Windows account as Revit. Open a test project in Revit before testing the connection.

## Codex in the ChatGPT desktop app

1. Open the local Codex workspace in the ChatGPT desktop app and open **Settings > MCP servers**.
2. Add a **STDIO** server named **revit_modeler**. Set the command to the path of your Windows Python launcher, and add two arguments in order, `-3` and the absolute path to `server/main.py` in this project. Start a new local Codex chat after saving.
3. If using the TOML editor instead, run `.\desktop-client-config.ps1 Codex` from this project folder and add the resulting section to your Codex configuration. Replace an existing section with the same server name and preserve the other settings.

Codex desktop reads its own MCP configuration; opening this folder alone does not register the server. Use an absolute path so the server starts regardless of the chat's working directory. Keep `server/tool-catalog.json` beside `server/main.py`. The MCP server can list tools without Revit, but a model read requires Revit and the matching add-in to be running.

See [OpenAI's MCP guide](https://learn.chatgpt.com/docs/extend/mcp).

## Claude Desktop

Follow the extension section of [README.md](README.md). Use the current bundle from `build/RevitModeler-ClaudeDesktop.mcpb`. If an older bundle is installed, replace it so Claude Desktop uses the current tool definitions.

## Test in each app

> Use the Revit Modeler MCP tool get_model_context. Tell me the active Revit project name and its levels. Do not edit the model.

A tool list only confirms that the client can launch the server. A reply with the project name and levels confirms that the server reached the running Revit add-in.
