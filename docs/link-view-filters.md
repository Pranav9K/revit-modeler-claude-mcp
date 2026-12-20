# Link View Filters inheritance

`set_link_view_filters_by_host_view` requests only the View Filters option of one Revit link instance in one host view. It must preserve Custom display settings. The current Revit 2024 build provides validation, inspection, a verified no-op, and an explicit unsupported-capability result. It does **not** implement a writable Custom-settings adapter on any Revit version.

## Version evidence and support

The installed `C:\Program Files\Autodesk\Revit 2024\RevitAPI.dll` was inspected with a metadata-only .NET probe:

- Assembly version: **24.3.60.0**; file version: **24.3.60.12** (Revit 2024.3).
- `RevitLinkGraphicsSettings` exposes only `IsValidObject`, `LinkedViewId`, and `LinkVisibilityType` as public declared properties. There is no `ViewFilterType` getter or setter.
- The accompanying `RevitAPI.xml` documentation for `View.SetLinkOverrides(ElementId, RevitLinkGraphicsSettings)` explicitly lists writing Custom visibility as unsupported. Its `LinkVisibilityType` documentation also warns that setting either overall host/link mode resets dependent settings.
- The repository builds a .NET Framework add-in against Revit 2024. The metadata probe and the entire add-in compile against the installed API; no newer property is referenced, invoked reflectively, or emulated with UI automation.

| API/build | Result in this implementation |
| --- | --- |
| Installed Revit 2024.3 / API 24.3.60.12 | Custom and By Linked View: unsupported, no writes. Explicit, inherited, or default By Host View: verified no-op. |
| Other Revit 2024 releases with the link graphics API (2024.1+) | Same public-API limitation; not runtime-tested here. |
| Revit 2024 releases without that API | Not a supported build target. |
| Revit 2025 and newer | Not supported by this .NET Framework build. No independent write adapter is enabled. |

The [Revit 2025 API additions](https://jeremytammik.github.io/tbc/a/doc/revit_2025_api_changes_and_additions.pdf) introduce `ViewFilterType` and support for writing Custom link overrides; the [2025 class reference](https://www.revitapidocs.com/2025/2673e53a-632b-327d-2bb3-b07fce16b81e.htm) documents it. That establishes availability of the API building block, **not** certification that this tool preserves every opaque category override on those releases. A separate build and native preservation tests are required before enabling a newer-version adapter.

## Inputs and preparation

```json
{
  "document_id": "<from get_model_context>",
  "view_id": "5663816",
  "link_instance_id": "12056852",
  "operation_id": "<unique operation id>"
}
```

`find_revit_tools` recognizes requests to change only linked View Filters or preserve Custom settings. `prepare_revit_call` validates all four arguments, can resolve a named host view, obtains the active document identity if omitted, and supplies an operation ID if needed. Obtain the link instance ID from `get_current_view_elements` with category `RVT Links`. Link-type IDs are rejected as targets.

## Inspection and results

`get_view_link_display` includes the existing `display_mode`, `settings_source`, and `linked_view_id`, plus:

- `display.view_filter_inheritance`: `ByHostView`, `ByLinkView`, or null.
- `display.view_filter_inheritance_source`: `instance`, `link_type`, or `default`. For Custom this identifies the containing graphics override's source, not a successfully read filter value.
- `display.view_filter_inheritance_status`: `inferred_from_display_mode` for non-Custom modes, otherwise `not_exposed_by_api`.
- `capabilities`: actual Revit version/build, independent write/read support flags, and an explanation of the API limit.

The effective snapshot first reads instance overrides, then the link-type overrides if the instance has none. It never assembles a partial replacement object from the publicly readable fields.

Successful no-ops use the existing receipt format:

```json
{
  "document_id": "...",
  "operation_id": "...",
  "committed": true,
  "elements": {
    "document_id": "...",
    "view_id": "...",
    "link_instance_id": "...",
    "changed": false,
    "before": { "view_filter_inheritance": "ByHostView", "settings_source": "link_type" },
    "after": { "view_filter_inheritance": "ByHostView", "settings_source": "link_type" },
    "unrelated_effective_settings_preserved": true,
    "preservation_basis": "no_settings_written"
  }
}
```

The real snapshots also include the other display fields described above and the capability object. `committed: true` means the enclosing no-op transaction completed; it does not claim that model settings changed.

Unsupported operations follow the bridge's exception convention: MCP `isError: true`, with JSON in the text content. It contains `code: "unsupported_capability"`, `capability: "link_view_filters_inheritance"`, identifiers, `committed: false`, `changed: false`, unchanged `before`/`after` snapshots, and the preservation/capability fields. No settings writer is called. A Custom link that already uses host filters also returns unsupported because Revit 2024 cannot determine that fact; the tool never invents a successful no-op for an unreadable setting.

## Transactions, templates, and retries

The shared `ModelCommands` dispatcher validates the active document identity and write availability, then runs the command in one Revit transaction. The command validates the graphics view and link instance. A view template controlling `VIS_GRAPHICS_RVT_LINKS` produces a clear error before a no-op or unsupported result; no template is detached or modified.

The only successful path is an already-effective By Host View setting. It re-reads the effective mode, filter inheritance, linked view, and source before commit. A mismatch throws and the enclosing transaction rolls back on disposal. No instance override is created when settings were inherited. For every rejection and no-op, all unrelated settings (including fields the public API cannot read), link documents, siblings, types, and other views are preserved because this command makes **zero override writes**.

Successful receipts use the existing session/document-scoped operation cache. Retry with identical arguments and the same operation ID to retrieve that receipt; a different edit under the same ID is rejected. Failed operations are not cached under the existing convention and are safely reevaluated on retry. Do not treat a cached successful receipt as a fresh read after manual model changes; use `get_view_link_display` for that.

## Verification

Run:

```powershell
python -m unittest discover -s tests
.\build.ps1
```

The new tests cover schema/discovery/preparation, unchanged operation IDs on retries, receipt/error transport, and metadata inspection of the installed Revit DLL. A C# fixture compiles the **production** `ViewLinkDisplayCommands.cs` with a 2024 API double and exercises explicit Custom settings, inherited Custom settings, unknowable already-host Custom settings, explicit/inherited/default host no-ops, template control, invalid link/view targets, unrecognized/newer runtimes, and failed read-back verification. Its regression snapshot includes opaque model/annotation/import overrides, phase/filter, detail, discipline, nested links, an unknown future field, type settings, sibling instances, and another view.

These fixtures are not native Revit integration tests. Actual document identity checks, transaction commit/rollback, session receipt caching, and full native settings preservation in a *writable newer-version adapter* require tests inside that Revit version. No supported mutation exists to exercise on 2024.3. Loading the new command into the running Revit process requires replacing the add-in and restarting Revit; the build does not install or restart it automatically.
