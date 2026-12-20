# RVT Links Underlay and Halftone

## Implementation status

**Native checkbox reads and writes are blocked by the Revit 2024 public API.** The connector now exposes that limitation explicitly. It does not implement a working replacement for changing these checkboxes in Revit's UI. No UI automation, private reflection, journal replay or binary model editing is used.

The installed RevitAPI.dll (24.3.60.12) exposes only `IsValidObject`, `LinkedViewId`, and `LinkVisibilityType` on `RevitLinkGraphicsSettings`. The metadata probe checks that it exposes no Underlay/Halftone member. The installed XML documents `OverrideGraphicSettings.Halftone` and `ViewPlan.SetUnderlayRange`, but these are different settings and cannot be substituted for the RVT Links checkboxes.

This distinction is also discussed in [Autodesk's API forum](https://forums.autodesk.com/t5/revit-api-forum/revit-links-halftone-underlay-checking/td-p/13669266). Even the [published 2026.4 link settings reference](https://help.autodesk.com/cloudhelp/2026/ENU/Revit-API-MainReference/files/html/2673e53a-632b-327d-2bb3-b07fce16b81e.htm) lists neither checkbox. This build does not claim support on newer versions; a version number alone never enables a writer.

## Tools

Find a host link instance with `get_current_view_elements`, category `RVT Links`. Link types and elements inside the linked document are not valid targets.

```json
{
  "document_id": "<active host document ID>",
  "view_id": "5663816",
  "link_instance_id": "12056852"
}
```

Pass these arguments to `get_link_display_flags`. It returns the target identifiers, loaded status, view-template control, display mode and its source, API capabilities, and:

```json
{
  "flags": {
    "underlay": {"value": null, "source": null, "status": "not_exposed_by_api"},
    "halftone": {"value": null, "source": null, "status": "not_exposed_by_api"}
  }
}
```

Both sources remain unknown: the source of the link's Display Settings does not establish the source of these separate checkboxes. Neither default settings, unloaded links nor By Host View prove that the flags are false. `get_view_link_display` also includes the same flag data. Capabilities include `link_underlay_read_supported`, `link_underlay_write_supported`, `link_halftone_read_supported` and `link_halftone_write_supported`, all false.

`set_link_display_flags` accepts the same target plus `operation_id` and at least one boolean, `underlay` or `halftone`. Omitted flags remain omitted. For example:

```json
{
  "document_id": "<active host document ID>",
  "view_id": "5663816",
  "link_instance_id": "12056852",
  "operation_id": "link-flags-1",
  "underlay": true,
  "halftone": false
}
```

This currently returns an MCP error (`isError: true`) with JSON text containing `code: unsupported_capability`, `capability: link_display_flags`, `committed: false`, `changed: false`, the requested booleans, unchanged before/after snapshots, and actual Revit version/build. Even a request that happens to match the UI state cannot return a successful no-op: that state is unreadable.

Invalid targets, missing/non-boolean edits, or a view template controlling RVT Links are rejected before the capability response. The shared dispatcher checks the active document and write availability. Preparation checks input validity only; `ready: true` is not a claim of runtime API support.

## Preservation and verification

The write handler makes zero settings writes. It never calls `SetLinkOverrides`, changes the overall display mode, creates an instance override from an inherited type override, or substitutes element graphics. Thus opaque Custom settings, sibling instances, link types, other views, linked documents and omitted flags stay untouched. A failed operation does not enter the successful receipt cache; identical retries are safely rejected again.

Tests exercise the production C# handler against the existing API double for explicit/inherited/default settings, all display modes, unknown/newer runtimes, unloaded links, template control, invalid targets, true/false requests, partial requests and repeated requests. Opaque Custom settings are compared before and after. Python tests cover schema validation, discovery, preparation and MCP error/null transport. The installed-API metadata test and full add-in compilation establish the actual SDK surface; the fixture is not a native Revit integration test.

```powershell
python -m unittest discover -s tests
.\build.ps1
```

A future real adapter must independently read and write each checkbox, preserve Custom settings and inheritance, and verify the resulting state in native Revit before enabling the capability. Do not remove the guard merely because a similarly named method appears.

Building does not install the DLL or restart Revit. Loading these capability endpoints requires installing the rebuilt DLL and restarting Revit and the MCP server. Installing them still does not make the checkboxes editable through the public API.
