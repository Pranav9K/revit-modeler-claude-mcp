# Use Revit Modeler from Claude Desktop

Claude Desktop is the supported desktop client for Revit Modeler at present. Install the Revit 2024 add-in using [README.md](README.md), then run Claude Desktop and Revit on the same Windows PC under the same Windows account.

## Install the extension

1. Open **Settings > Desktop app** in Claude Desktop, then select **Manage** next to **Extensions**. Some versions show **Settings > Extensions** directly.
2. Open **Advanced settings**, choose **Install Extension**, and select the matching `build/RevitModeler-ClaudeDesktop.mcpb` bundle.
3. Open **+ > Connectors** in a Claude Desktop chat and confirm that **Revit Modeler** appears. If it does not, quit and reopen Claude Desktop.

The extension bundles the MCP server. Keep the Revit add-in and extension from the same build.

## Check the connection

Open a test project in Revit 2024, then send this prompt in Claude Desktop:

> Use the Revit Modeler MCP tool `get_model_context`. Tell me the active Revit project name and its levels. Do not edit the model.

A tool list confirms that Claude Desktop loaded the extension. A reply with the project name and levels confirms that it reached the running Revit add-in.
