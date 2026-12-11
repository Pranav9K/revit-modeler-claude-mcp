# Revit Modeler for Claude Desktop and Codex

Use plain-language instructions in Claude Desktop or Codex in the ChatGPT desktop app to inspect and edit an open Autodesk Revit 2024 project. Run the MCP server and matching Revit add-in on the same Windows PC. This build exposes 59 tools for model inspection, editing and annotation.

## 1. Check the prerequisites

- A 64-bit Windows PC with Autodesk Revit 2024 and either Claude Desktop or Codex in the ChatGPT desktop app.
- Python 3.10 or later with the Windows Python launcher. Open PowerShell and run `py -3 --version`. You should see a Python version such as 3.14.7.
- Run both applications under the same Windows account. Use a writable Revit project when you want to make changes.

## 2. Get the installation files

Use add-in files from the same build. For Claude Desktop, use the matching extension bundle too. Look under **Assets** in [GitHub Releases](https://github.com/Pranav9K/revit-ai-assistant/releases) or get the files directly from the maintainer. Codex also needs this repository's `server/main.py` and `server/tool-catalog.json` at a stable local path.

To build from this checkout, run `.\build.ps1` and `py -3 package_desktop.py` in PowerShell. The resulting DLL and Claude extension bundle are in `build/`. Close Revit before installing a rebuilt DLL, then restart it; replacing a file does not update an add-in already loaded in Revit.

| File | Where it goes |
| --- | --- |
| `RevitModeler.addin` | `%APPDATA%\Autodesk\Revit\Addins\2024\RevitModeler.addin` |
| `RevitModeler.dll` | `%APPDATA%\Autodesk\Revit\Addins\2024\ClaudeRevitModeler\RevitModeler.dll` |
| `RevitModeler-ClaudeDesktop.mcpb` | Claude Desktop's extension installer |
| `server/main.py` and `server/tool-catalog.json` | Keep together in the local checkout used by Codex |

## 3. Install the Revit add-in

1. Close Revit 2024.
2. Press **Windows + R**, enter `%APPDATA%\Autodesk\Revit\Addins\2024`, and press **Enter**. If the folder is missing, create it in File Explorer.
3. Copy `RevitModeler.addin` into the `2024` folder.
4. Inside `2024`, create a folder named `ClaudeRevitModeler` and put `RevitModeler.dll` in it.
5. Start Revit 2024. If prompted, review and load **Revit Modeler**. Open a blank project for the first test.

## 4. Install the Claude Desktop extension

1. In Claude Desktop, open **Settings > Desktop app**, then select **Manage** next to **Extensions**. Some versions show **Settings > Extensions** directly.
2. Open **Advanced settings**, choose **Install Extension**, and select `RevitModeler-ClaudeDesktop.mcpb`.
3. Complete the installation, then open **+ > Connectors** in a Claude Desktop chat and check for **Revit Modeler**. If it is missing, quit and reopen Claude Desktop.

For managed accounts, your organization may need to make the extension available. See the [Claude Desktop extension guide](https://support.claude.com/en/articles/10949351-getting-started-with-local-mcp-servers-on-claude-desktop).

## 5. Connect Codex in the ChatGPT desktop app

1. In the ChatGPT desktop app, open **Settings > MCP servers** and add a local **STDIO** server named **revit_modeler**.
2. Set the command to the absolute path of `py.exe`. Add `-3` and the absolute path to this checkout's `server/main.py` as its two arguments, in that order. Keep `server/tool-catalog.json` beside `main.py`.
3. Save the server and start a new local Codex chat. For a ready-to-paste TOML entry, run `.\desktop-client-config.ps1 Codex` in this project folder and merge its output into your Codex configuration.

Opening the repository alone does not register the server in Codex. See [desktop-clients.md](desktop-clients.md) for the Codex configuration details and [OpenAI's MCP guide](https://learn.chatgpt.com/docs/extend/mcp) for the desktop app's MCP settings.

## 6. Verify the connection in a test project

With a blank Revit project open, send this prompt in Claude Desktop or a new local Codex chat.

> Use Revit Modeler to tell me the open project name and list its levels in metres. Use `get_model_context` and `get_levels`. Do not edit the project.

Once the client reports the correct project, try one edit. Replace **Level 1** with a level that exists in your test project.

> Use Revit Modeler to create one straight basic wall on Level 1, from (0, 0) to (3, 0) metres. Make it 2.7 metres high and 200 millimetres thick. Tell me the element ID.

Approve the tool request if prompted. Check that the wall appears in Revit, then use **Undo** to remove the test edit.

## Place and resize annotations

Version 1.2.0 adds automatic annotation placement in Revit 2024 floor plans. Use the matching Revit add-in and desktop extension from the same build.

| What you want | What to ask your AI application |
| --- | --- |
| Tag cable tray supports | “In FIRST FLOOR PLAN, tag the untagged SUPPORT TYPE-4 elements with the cable tray support tag family. Place each label close to, but outside, its support in clear space. Check for overlap and report crowded locations.” |
| Tidy existing tags | “Rearrange the existing UNISTRUT 1 tags in FIRST FLOOR PLAN. Keep clear tags near their supports and tell me which ones still need review.” |
| Add a note beside an element | “Place a 2.5 mm text note reading ‘Maintain access’ beside the selected tray. You can reduce it to 2 mm if space is tight.” |
| Change printed size | “Increase the selected notes to 3 mm and check their spacing again.” For tags, ask “List the loaded size variants for the selected support tag, then apply the smaller variant with the same label.” |

Element tags can find their own attachment target and head position from the supplied element ID. Text notes and standalone Generic Annotation symbols can use a host or linked element as a placement anchor. Measurement notes use the measured element. Room tags and area notes search within the room. An existing text note remains independent of the element used for its initial placement.

Automatic placement measures the annotation after Revit regenerates the view. It searches up to **32 mm on paper** from the anchor with **1 mm of clearance** from measured obstacles. It checks neighboring host annotations, common model categories and nearby visible linked model geometry. Straight, horizontal cable trays use their run and section dimensions so labels can fit beside diagonal trays. Other elements generally use conservative view-projected bounding boxes. The search stays inside an active model crop. Split crops require exact placement. Background floors, linked-view annotations and imported drawing linework are outside the obstacle checks. Visually review congested areas.

For existing annotations, `layout_annotations` accepts up to 50 IDs per call and returns each applied position and size or type, plus skipped items. It keeps a clear tag near its target in place, or searches near that target. Notes and standalone symbols search near their current position. New calls with explicit XY retain exact placement unless you request `placement: auto`. Exact placement also lets you resize in place. Native dimension baselines and spot elevation witness points continue to use their specified references.

When an exact tag position is needed, `create_annotation_tag` uses host-model XY coordinates in metres. Measure the support and the placed tag in the view to check that the label sits beside the support rather than on it. Exact placement does not run the automatic obstacle search, so review nearby notes and model elements in a crowded plan.

Text sizes use printed millimetres. An explicit size stays fixed unless you supply a minimum. With default sizing, notes can step down to 2 mm if needed. The tool duplicates or reuses a text style for the chosen size, so other notes sharing the original style keep their size. For family labels, `get_annotation_size_options` lists compatible types. Choose a loaded larger or smaller type, or specify a smaller fallback type for use when placement at the preferred size fails. A family with one fixed label size needs another size variant loaded to offer a different printed size.

## Other current tools

| Task | Tools |
| --- | --- |
| Create and assign materials | `create_material`, `assign_material` |
| Find and tag rooms in loaded Revit links | `find_linked_rooms`, `create_room_tag` |
| Locate surfaces and place native spot elevations | `find_spot_elevation_surfaces`, `create_spot_elevation` |

Linked room tags and spot elevations are placed in the host floor plan. Check the returned link instance and surface references before creating them. Revit derives spot elevation values from the selected geometry and type.

## View Range and Plan Regions

The current 59-tool catalog includes these plan-view tools.

| Tool | What it does |
| --- | --- |
| `get_view_range` | Reads Top, Cut Plane, Bottom and View Depth references and offsets, plus view-template control. |
| `set_view_range` | Changes specified planes in one transaction and returns the previous and applied settings. |
| `get_plan_regions` | Lists regions belonging to a plan, with IDs, hidden status and available bounding boxes. |
| `open_plan_region_editor` | Starts Revit's interactive region creation command, or selects an existing region in its owner view for editing in Properties and with boundary handles. |

For View Range, supply offsets in metres relative to the specified host Level ID. The references `associated`, `above`, `below` and `unlimited` are also accepted. Unlimited requires a zero offset and a Top, Bottom or View Depth plane. Explicit Level IDs make the referenced elevations unambiguous. Revit checks plane ordering using the full resulting range. A view template that controls View Range must be adjusted in Revit before the tool can edit that view's range.

Send a prompt such as the following in Claude Desktop or Codex.

> Read the active floor plan's View Range. Set its Cut Plane to 1.2 metres above the associated level, then report the applied settings.

For a new region, ask the app to start Plan Region creation in the intended view. In Revit, draw a closed boundary, click **Edit** beside **View Range** in Properties, enter the levels and offsets, then finish edit mode. For an existing region, ask the app to list regions and select the intended region for editing. Use its Properties and boundary shape handles to make the changes.

Revit 2024 provides plan-region range and boundary editing in its interface. The public API exposes plan-view ranges and an interactive Plan Region command. The region tools return `requires_user_interaction` and instructions for completing those steps. Region bounding boxes describe the available model-axis bounds. [Autodesk's plan-view API guide](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-API/files/Revit_API_Developers_Guide/Basic_Interaction_with_Revit_Elements/Views/View_Types/Revit_API_Revit_API_Developers_Guide_Basic_Interaction_with_Revit_Elements_Views_View_Types_ViewPlan_html.html), [Plan Region API discussion](https://forums.autodesk.com/t5/revit-api-forum/planviewrange-from-plan-region/td-p/7352270), [Plan Region creation guide](https://help.autodesk.com/cloudhelp/2024/ENU/RevitLT-DocumentPresent/files/GUID-594B7B97-0D59-4B03-9544-E403BD03BE48.htm).

To load a rebuilt add-in, save and close Revit, run `.\build.ps1 -Install` from the project folder, and reopen Revit. Replace the Claude Desktop extension with the matching `build/RevitModeler-ClaudeDesktop.mcpb`, or restart the Revit Modeler MCP server in Codex so it reads the current `server` files.

## Troubleshooting

- **Python is missing.** Install Python with the Windows launcher, check `py -3 --version` in a new PowerShell window, and restart Claude Desktop.
- **Revit Modeler can't connect.** Confirm Revit 2024 is open with a project, both apps use the same Windows account, and the add-in files are in the locations above.
- **MCP tools appear, but model reads fail.** The Python server is running, but its Revit pipe may be busy or the add-in may be unavailable. Finish any Revit modal dialog and retry. If the pipe stays busy, save or close your model as appropriate and restart Revit to load the current DLL.
- **Some tools fail after an update.** Close Revit and replace the DLL and manifest. Remove the previous Revit Modeler extension in Claude Desktop and install the matching bundle. Older builds can show the same extension version, so use the files supplied together.
- **Revit reports a missing DLL named `revit-mcp-plugin.dll`.** If your organization no longer uses that older plugin, ask IT to disable `revit-mcp-plugin.addin` in `C:\ProgramData\Autodesk\Revit\Addins\2024`. Keep `RevitModeler.addin` in place for Revit Modeler.
"# revit-modeler-mcp" 
