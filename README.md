# Revit Modeler

Use Claude Desktop to inspect and edit an open Revit 2024 project on the same Windows PC.

## Before you start

You need Autodesk Revit 2024, Claude Desktop for Windows and Python 3.10 or later with the Python launcher (`py`). Install Python from https://www.python.org/downloads/windows/ if needed. Run Revit and Claude Desktop under the same Windows account.

Extract the entire installation ZIP first. Keep the files together.

## 1. Install the Revit add-in

1. Save your work and close Revit.
2. Press **Windows + R**, enter `%APPDATA%\Autodesk\Revit\Addins\2024` and press Enter. Create the folder if it does not exist.
3. Copy `RevitModeler.addin` from the extracted package into the 2024 folder.
4. Copy the entire `ClaudeRevitModeler` folder into the same 2024 folder. It must contain `RevitModeler.dll`.

The resulting files should be

```text
2024\RevitModeler.addin
2024\ClaudeRevitModeler\RevitModeler.dll
```

## 2. Install the Claude Desktop extension

1. Open Claude Desktop and go to **Settings → Extensions**. Some versions show **Settings → Desktop app → Manage**.
2. Choose **Advanced settings → Install Extension**.
3. Select `RevitModeler-ClaudeDesktop.mcpb` from the extracted package and complete installation.
4. If updating, replace the previous Revit Modeler extension with this one. Restart Claude Desktop.

## 3. Check the connection

1. Start Revit 2024 and open a test project. Review any add-in loading prompt.
2. In Claude Desktop, check **+ → Connectors** for Revit Modeler.
3. Ask “Which Revit project is open? List its loaded structural framing types.”

## If it does not connect

- Confirm both apps use the same Windows account and a Revit project is open.
- Finish any open Revit dialogs and restart both apps.
- Check that the two Revit files are in the locations above.
- In PowerShell, run `py -3 --version` to check Python is available.
- For updates, use the DLL and Claude extension from the same package.

## Everyday requests

Ask in plain language. Include the view, level, element family or type, and dimensions when relevant.

| Task | Example request |
| --- | --- |
| Inspect a plan | “Tell me which elements are visible in FIRST FLOOR PLAN.” |
| Find missing tags | “Find SUPPORT TYPE-4 elements with an empty SUPPORT_TAG parameter in FIRST FLOOR PLAN.” |
| Color cable trays | “In FIRST FLOOR PLAN, color cable trays and fittings with Comments LV or CC magenta, and FO blue. Keep existing graphics where possible.” |
| Check linked models | “Show the display settings for the architectural link in FIRST FLOOR PLAN.” |
| Route a tray | “Route a 300 × 75 mm cable tray on Level 1 from (0, 0, 3) to (5, 0, 3), then to (5, 4, 3) metres. Use a type with compatible elbows.” |
| Place a beam | “List loaded framing types, then place a beam using the W310×39 section from (0, 0, 4) to (6, 0, 5) metres on Level 2.” |
| Add labels | “Tag untagged SUPPORT TYPE-4 elements in FIRST FLOOR PLAN. Keep labels close to the supports and report any that do not fit.” |
| Adjust a plan | “Read the active plan's View Range, then set the Cut Plane to 1.2 m above the associated level.” |

For edits, ask for a summary of changes and review the result in Revit. Use a test project for unfamiliar operations. Coordinates are measured from Revit's internal origin unless the tool says otherwise.

## Visibility and linked models

View filters can change visibility, colors, lines and fills. View templates, hidden elements, worksets and View Range can also affect what you see. Ask Claude to inspect these settings when elements are missing.

In Revit 2024, the connector can report available link display information. The API does not expose the custom RVT link **Underlay** and **Halftone** checkboxes for direct editing. To change those while keeping other custom settings, use **Visibility/Graphics → Revit Links → Display Settings** in Revit. See [link display details](docs/link-display-flags.md).

## Troubleshooting

- **No connector:** Restart Claude Desktop and check that the extension is installed.
- **Cannot connect to Revit:** Open a project, finish any Revit dialogs and check that both apps use the same Windows account.
- **Tools fail after an update:** Reinstall the matching add-in and desktop extension, then restart both apps.
- **Elements are still hidden:** Check the view template, category visibility, filters, worksets and View Range.
