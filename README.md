# Revit Modeler

Use Claude Desktop to inspect and edit an open Revit 2024 project on the same Windows PC. The Revit add-in makes the changes in your model.

## Get started

You need Revit 2024, Claude Desktop and Python 3.10 or later. Run Revit and Claude Desktop under the same Windows account.

1. Save your work and close Revit.
2. Open PowerShell in this repository and run

   ```powershell
   .\build.ps1 -Install
   py -3 package_desktop.py
   ```

3. In Claude Desktop, open **Settings → Extensions** (or **Settings → Desktop app → Manage**). Choose **Advanced settings → Install Extension** and select `build/RevitModeler-ClaudeDesktop.mcpb`.
4. Open Revit and your project. In a Claude Desktop chat, check **+ → Connectors** for Revit Modeler.

To verify the connection, ask

> Which Revit project is open? List its loaded structural framing types.

If you update the add-in, close Revit before installing the new build. Install the matching desktop extension and restart both apps.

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

## Technical reference

- [Full technical guide](README-technical.md) covers tool inputs, examples and build tests.
- [Tool catalog](server/tool-catalog.json) lists available tools and arguments.
- [Desktop connection guide](desktop-clients.md) covers connection checks.
- [Link view filters](docs/link-view-filters.md) explains API limitations.

Run automated tests from the repository root with `py -3 -m unittest discover -s tests`. Live tests create model elements, so use a disposable project. See the technical guide for commands.
