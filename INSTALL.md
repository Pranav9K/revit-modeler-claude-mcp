# Install Revit Modeler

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
