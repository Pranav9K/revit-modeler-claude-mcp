# Revit Modeler for Claude Desktop

Revit Modeler connects Claude Desktop to an open **Autodesk Revit 2024** project on the same Windows PC. Version **1.0.0** offers **75 MCP tools** in the full extension and **14** in the optional starter extension. The desktop server handles tool discovery and argument checks. The Revit add-in performs project reads and edits.

| What you want to do | Where to start |
| --- | --- |
| Help a smaller model choose a tool and build a valid call | [Guided tool use](#guided-tool-use) |
| Place a native beam or brace from a loaded family section | [Structural framing](#place-structural-beams-and-braces) |
| Route a cable tray or conduit with elbows | [Electrical routing](#route-cable-trays-and-conduits-in-3d) |
| Color-code cable trays and set the architectural background to halftone | [View filters](#view-filters) |
| Model a custom sloped member, cylinder or taper | [3D solids](#model-3d-solids) |
| Find supports with empty tags, read parameters in bulk or locate elements by grid | [Support and tag inspection](#inspect-supports-and-tags) |
| Place tags, callouts, dimensions and notes | [Annotations](#place-and-resize-annotations) |
| Inspect plan regions or change a plan's cut plane | [View Range and Plan Regions](#view-range-and-plan-regions) |

For tool names, arguments and units, see the [complete tool catalog](server/tool-catalog.json).

## Guided tool use

1. Call `find_revit_tools` with a short task, such as `{"task":"find empty support tags","read_only":true}`. It searches the installed catalog and returns up to three matches with their input names.
2. Call `prepare_revit_call` with the chosen tool and the arguments you know. For the support example, use `{"tool":"query_elements","inputs":{"family":"SUPPORT TYPE-4","parameter":"SUPPORT_TAG","is_empty":true}}`. For incomplete calls, the helper identifies missing fields or an input to correct.
3. When `ready` is true, send the returned `call.name` and `call.arguments` to MCP's `tools/call`. Preparation checks the server's input rules. Revit checks project-specific requirements, such as loaded types and valid geometry, when the tool runs.

If a tool requires a document ID and you omit it, preparation reads the active project's ID and returns its title for confirmation. If you already have the intended project's ID, pass it in `inputs`. Preparation also supplies a missing operation ID for tools that use one. After an uncertain edit outcome, reuse the original prepared call with its operation ID.

For clients with a small tool limit or context window, build the starter bundle with `py -3 package_desktop.py --starter`. Install `build/RevitModeler-Starter-ClaudeDesktop.mcpb` and enable only **Revit Modeler Starter** in that chat. It includes the guidance tools, project and selection inspection, parameter queries, tag reading, measurement, walls, rectangular rooms, text notes and round solids. Enable the full extension when you need other workflows. Both bundles use the same Revit add-in.

### Use project names and engineering units

`resolve_revit_target` looks up host elements, levels, views and types. For example, supply `{"kind":"floor_plan","name":"Lighting Plan","level":"Level 2"}`. A unique case-insensitive exact name resolves to an ID. Duplicate or partial names return candidates with their IDs, families, categories and levels. Use these details to refine the request or choose the intended ID.

`normalize_revit_dimensions` accepts decimal quantities in mm, cm, m, in or ft. With `{"quantity":"600 mm diameter","target":"radius_m"}` it returns `0.3`. For `elevation_m`, use an explicit datum such as `"3 m absolute"` or `"3 m above Level 2"`. A relative elevation uses the named host level's project elevation.

Both helpers also work inside `prepare_revit_call`. For document-bound modelling tools, pass `{"name":"…"}` for a level, view ID, host element ID or supported family type ID. Optional `family`, `category` and `level` narrow the lookup. The example below prepares a tapered solid starting 3 m above Level 2. Its base and top diameters become radii of 0.3 m and 0.15 m. Repeated level references use the same lookup within that call.

```json
{
  "tool": "create_round_solid",
  "inputs": {
    "name": "Tapered sleeve",
    "start_m": [0, 0, "3 m above Level 2"],
    "end_m": [0, 0, "5 m above Level 2"],
    "start_radius_m": "600 mm diameter",
    "end_radius_m": "300 mm diameter"
  }
}
```

Plain numeric inputs retain the target tool's documented units. For example, numeric Z coordinates in this call already represent absolute host-model metres. Inspect the returned project and normalized arguments before using the prepared call.

## Build and install

Use a 64-bit Windows PC with Revit 2024, Claude Desktop and Python 3.10 or later. Check Python with `py -3 --version` in PowerShell. Run Revit and Claude Desktop under the same Windows account.

For a first install or an update, save your project and close Revit. Run both commands in PowerShell from the repository root.

```powershell
.\build.ps1 -Install
py -3 package_desktop.py
```

The first command builds the DLL and installs it with its manifest in your Revit 2024 add-ins folder. To build the DLL only, use `.\build.ps1`. The second command packages the desktop extension in `build/` and verifies that its server lists the expected tools.

| File in the checkout | Where it goes |
| --- | --- |
| `addin/RevitModeler.addin` | `%APPDATA%\Autodesk\Revit\Addins\2024\RevitModeler.addin` |
| `build/RevitModeler.dll` | `%APPDATA%\Autodesk\Revit\Addins\2024\ClaudeRevitModeler\RevitModeler.dll` |
| `build/RevitModeler-ClaudeDesktop.mcpb` | Claude Desktop's extension installer |

### Load the matching desktop extension

1. In Claude Desktop, open **Settings > Desktop app**, then select **Manage** next to **Extensions**. Some versions show **Settings > Extensions** directly.
2. Open **Advanced settings**, choose **Install Extension**, and select the newly built `build/RevitModeler-ClaudeDesktop.mcpb`. When updating, replace the previous Revit Modeler extension.
3. Complete the installation, then open **+ > Connectors** in a Claude Desktop chat and check for **Revit Modeler**. If it is missing, quit and reopen Claude Desktop.

For managed accounts, your organization may need to make the extension available. See the [Claude Desktop extension guide](https://support.claude.com/en/articles/10949351-getting-started-with-local-mcp-servers-on-claude-desktop).

See [desktop-clients.md](desktop-clients.md) for the Claude Desktop connection check.

### Verify the installed tools

Start Revit 2024 and open a test project. If Revit prompts you to load **Revit Modeler**, review the prompt. In Claude Desktop, try this read-only check.

> Use `get_model_context` to tell me which project is open. Then use `get_structural_framing_types` to list its loaded framing sections.

A successful framing query confirms the extension and the running add-in both recognize the new tool. An empty list means the project has no eligible framing types loaded.

Once the client reports the correct project, try one edit. Replace **Level 1** with a level that exists in your test project.

> Use Revit Modeler to create one straight basic wall on Level 1, from (0, 0) to (3, 0) metres. Make it 2.7 metres high and 200 millimetres thick. Tell me the element ID.

Approve the tool request if prompted. Check that the wall appears in Revit, then use **Undo** to remove the test edit.

## Place and resize annotations

Automatic annotation placement is available in Revit 2024 floor plans. Use the matching Revit add-in and desktop extension from the same build.

| What you want | What to ask Claude Desktop |
| --- | --- |
| Tag cable tray supports | “In FIRST FLOOR PLAN, tag the untagged SUPPORT TYPE-4 elements with the cable tray support tag family. Align each tag with the lower end of its support on the left. Report any that do not fit.” |
| Tidy existing tags | “Rearrange the existing UNISTRUT 1 tags in FIRST FLOOR PLAN using the same leaderless support layout.” |
| Label a support with text | “Place an editable S44 text note beside the selected support.” |
| Call out a cable tray | “Create a red callout for the selected tray. Put each supplied specification on its own row and point one leader to the tray.” |
| Add a general note | “Place a plain 2.5 mm note reading ‘Maintain access’ beside the selected tray.” |
| Change printed size | “Increase the selected notes to 3 mm and check their spacing again.” For tags, ask “List the loaded size variants for the selected support tag, then apply the smaller variant with the same label.” |

Element tags can find their own attachment target and head position from the supplied element ID. Text notes and standalone Generic Annotation symbols can use a host or linked element as a placement anchor. Measurement notes use the measured element. Room tags and area notes search within the room. An existing text note remains independent of the element used for its initial placement.

`create_text_note` chooses the style from the host or linked anchor. Supports get the leaderless, bottom-aligned layout described below. Cable trays and tray fittings get a red callout. Other anchors and standalone XY notes use plain text. Set `note_style` to `support_label`, `tray_callout`, or `plain` to choose explicitly.

For a tray callout, pass the desired specification lines in `text`. Each line becomes an editable, right-aligned Revit text note with the same border width. One leader runs from the middle row to the anchor, or to `leader_end_xy_m` for a specific point along the run. Automatic placement starts 6 printed mm to the left of the tip and checks clearance for the complete block. To align several blocks in a column, supply the same view-horizontal position for their top-right corners using `note_xy_m` and choose `note_style: tray_callout`. The result includes every row ID in `text_note_ids` and the row carrying the leader in `leader_note_id`. Select all rows when moving the complete callout.

Automatic support tagging tests both sides of the support and places the horizontal label on the clear side closest to its insertion point. The measured bottom edges align, with a **1 mm printed gap** between the label and the support. The tag has no leader, stays within **3 printed mm** of the insertion point, and displays the value from its Revit family. This default applies to fabrication hangers and to family or type names containing the words Support, Hanger or Unistrut. For a custom name, set `support_layout` to `true`. An explicit tag XY overrides automatic layout, but a leaderless support tag farther than 3 printed mm is rejected; use a leader for an intentionally distant label. Automatic layout of existing single-target support tags also applies this alignment and removes the leader on success. If neither side is clear or close enough, the tool tries any supplied fallback type and reports a conflict if it still cannot fit.

Automatic placement measures the annotation after Revit regenerates the view. The general placement search extends up to **32 mm on paper** from the anchor. Both support and general placement check for **1 mm of clearance** from neighboring host annotations, common model categories and nearby visible linked model geometry. Straight, horizontal cable trays use their run and section dimensions so labels can fit beside diagonal trays. Other elements generally use conservative view-projected bounding boxes. The search stays inside an active model crop. Split crops require exact placement. Background floors, linked-view annotations and imported drawing linework are outside the obstacle checks. Visually review congested areas.

For existing annotations, `layout_annotations` accepts up to 50 IDs per call and returns each applied position and size or type, plus skipped items. With general tag placement it keeps a clear tag near its target in place, or searches near that target. Notes and standalone symbols search near their current position. New calls with explicit XY retain exact placement unless you request `placement: auto`. Exact placement also lets you resize in place. Native dimension baselines and spot elevation witness points continue to use their specified references.

When an exact tag position is needed, `create_annotation_tag` uses host-model XY coordinates in metres. Measure the support and the placed tag in the view to check that the label sits beside the support rather than on it. Exact placement does not run the automatic obstacle search, so review nearby notes and model elements in a crowded plan.

Text sizes use printed millimetres. An explicit size stays fixed unless you supply a minimum. With default sizing, notes can step down to 2 mm if needed. The tool duplicates or reuses a text style for the chosen size, so other notes sharing the original style keep their size. For family labels, `get_annotation_size_options` lists compatible types. Choose a loaded larger or smaller type, or specify a smaller fallback type for use when placement at the preferred size fails. A family with one fixed label size needs another size variant loaded to offer a different printed size.

## Model 3D solids

Use `create_prismatic_member` for a straight member with a custom polygon cross-section. Use `create_round_solid` for a cylinder, cone or circular taper. Both create a Generic Model DirectShape and return its Revit element ID and volume in cubic metres. The start and end points use model XYZ in metres from Revit's internal origin. Each creation is one undo step.

| Example request | Tool inputs |
| --- | --- |
| Create a member 400 mm wide and 200 mm deep, rising from (0, 0, 2) to (3, 0, 6) metres. | `create_prismatic_member` with `start_m: [0,0,2]`, `end_m: [3,0,6]` and `profile_m: [[-0.2,-0.1],[0.2,-0.1],[0.2,0.1],[-0.2,0.1]]`. |
| Create a tapered solid 2 m high, 600 mm in diameter at its base and 300 mm at its top. | `create_round_solid` with `start_m: [0,0,0]`, `end_m: [0,0,2]`, `start_radius_m: 0.3` and `end_radius_m: 0.15`. Equal radii give a cylinder. Set either radius to zero for a cone. |

For a prismatic member the profile is perpendicular to its axis. Its first coordinate runs horizontally along model Z crossed with the member direction (model X for a vertical member). The second follows the right-hand rule. Optional `roll_deg` rotates the section around the axis. Supply a `name`, the `document_id` from `get_model_context` and a unique `operation_id` with either tool.

## Place structural beams and braces

Use `get_structural_framing_types` to find the loaded framing family and section you want. Then use `create_structural_beam` or `create_structural_brace` with its `type_id`, a reference `level`, and two XYZ endpoints in metres from the host internal origin. Optional `rotation_deg` sets the member's Revit cross-section rotation.

> On Level 2, use the loaded W310×39 section to place a beam from (0, 0, 4) to (6, 0, 5) metres. Report the element ID and sloped length.

The resulting beam or brace is a native Structural Framing instance. The returned endpoints and length describe its Revit location line. Joins and cutbacks can change the physical end faces.

## Route cable trays and conduits in 3D

`get_electrical_routing_catalog` lists the project's cable tray and conduit type IDs, which types support fittings, tray sizes and conduit trade diameters by standard. Use `get_model_context` for the document ID and reference level.

| Tool | Example request |
| --- | --- |
| `create_cable_tray_run` | “Route a 300 × 75 mm cable tray on Level 1 from (0, 0, 3) to (5, 0, 3), then turn to (5, 4, 3). Use a tray type with fittings.” |
| `create_conduit_run` | “Run a conduit horizontally for 4 m, then turn vertically up 2 m. Start at (0, 2, 3) and use the selected type's 25 mm nominal trade diameter.” |

Pass two to 32 centreline points in `path_m`. All three coordinates use metres from the host internal origin. The level identifies the run's reference level. Tray width and height and conduit trade diameter use millimetres. Each interior point marks a bend where Revit trims the legs and inserts a compatible elbow. Bend angles, sizes, and available straight lengths must suit the project's fitting families.

The result includes segment IDs, final trimmed endpoints, lengths, and elbow IDs. Each run is one undo step. A failed bend rolls back the entire run.

## Inspect supports and tags

To find Telephone Devices in the family `SUPPORT TYPE-4` with an empty tag, call `query_elements` with these arguments. Add the project's exact tray length and height parameter names to `parameters` to read them in the same rows.

```json
{
  "category": "Telephone Devices",
  "family": "SUPPORT TYPE-4",
  "parameter": "SUPPORT_TAG",
  "is_empty": true,
  "parameters": ["SUPPORT_TAG"]
}
```

Each row includes the element ID, family, type, level and host-model XYZ in metres. Locations use the insertion point, curve midpoint or model bounding-box centre, whichever is available. To find a specific label, replace `"is_empty": true` with `"value": "S44"`. The empty filter matches a bound parameter with an unset, empty or whitespace value.

| Tool | What it returns |
| --- | --- |
| `get_bulk_parameters` | Pass up to 500 numeric `element_ids` and 24 exact names in `parameters`. Each row contains the requested values in Revit's display units. Instance parameters take priority over type parameters. Missing keys indicate unbound parameters. Unknown IDs and duplicate parameter bindings have explicit errors. |
| `get_element_grid_locations` | Pass `element_ids` to get the nearest intersection of two host grid curves in plan, its XY and each named grid's signed offset in metres. For vertical and horizontal grids, positive means increasing model X and Y respectively. For rotated grids, the normal points toward its positive dominant axis. Arc offsets are positive outward. The search uses model grid extents. |
| `get_grids` | Each grid has a curve kind and start, midpoint and end coordinates in metres. These three points also describe a curved grid. |
| `get_view_tags` | Supply a numeric `view_id` or use the active view. Read element, room, space and area tags with their text, tag-head XYZ in host metres and tagged element IDs. Linked targets include the link instance ID. An unreadable label has null text. |

For `query_elements` and `get_view_tags`, pass the returned `next_after_id` as `after_id` with the same filters to read another page. A null cursor means the page is the last one.

## Other current tools

| Task | Tools |
| --- | --- |
| Draw walls, doors, windows, floors, ceilings and roofs | `draw_wall`, `draw_door`, `draw_window`, `draw_floor`, `draw_ceiling`, `draw_roof` |
| Place loaded components and columns | `get_draw_catalog`, `draw_component`, `draw_column` |
| Create a vertical extrusion and revise its profile in place | `create_extrusion`, `reshape_extrusion` |
| Create and assign materials | `create_material`, `assign_material` |
| Find and tag rooms in loaded Revit links | `find_linked_rooms`, `create_room_tag` |
| Locate surfaces and place native spot elevations | `find_spot_elevation_surfaces`, `create_spot_elevation` |

Linked room tags and spot elevations are placed in the host floor plan. Check the returned link instance and surface references before creating them. Revit derives spot elevation values from the selected geometry and type.

## View Range and Plan Regions

The tool catalog includes these plan-view tools.

| Tool | What it does |
| --- | --- |
| `get_view_range` | Reads Top, Cut Plane, Bottom and View Depth references and offsets, plus view-template control. |
| `set_view_range` | Changes specified planes in one transaction and returns the previous and applied settings. |
| `get_plan_regions` | Lists regions belonging to a plan, with IDs, hidden status and available bounding boxes. |
| `open_plan_region_editor` | Starts Revit's interactive region creation command, or selects an existing region in its owner view for editing in Properties and with boundary handles. |

For View Range, supply offsets in metres relative to the specified host Level ID. The references `associated`, `above`, `below` and `unlimited` are also accepted. Unlimited requires a zero offset and a Top, Bottom or View Depth plane. Explicit Level IDs make the referenced elevations unambiguous. Revit checks plane ordering using the full resulting range. A view template that controls View Range must be adjusted in Revit before the tool can edit that view's range.

Send a prompt such as the following in Claude Desktop.

> Read the active floor plan's View Range. Set its Cut Plane to 1.2 metres above the associated level, then report the applied settings.

For a new region, ask the app to start Plan Region creation in the intended view. In Revit, draw a closed boundary, click **Edit** beside **View Range** in Properties, enter the levels and offsets, then finish edit mode. For an existing region, ask the app to list regions and select the intended region for editing. Use its Properties and boundary shape handles to make the changes.

Revit 2024 provides plan-region range and boundary editing in its interface. The public API exposes plan-view ranges and an interactive Plan Region command. The region tools return `requires_user_interaction` and instructions for completing those steps. Region bounding boxes describe the available model-axis bounds. [Autodesk's plan-view API guide](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-API/files/Revit_API_Developers_Guide/Basic_Interaction_with_Revit_Elements/Views/View_Types/Revit_API_Revit_API_Developers_Guide_Basic_Interaction_with_Revit_Elements_Views_View_Types_ViewPlan_html.html), [Plan Region API discussion](https://forums.autodesk.com/t5/revit-api-forum/planviewrange-from-plan-region/td-p/7352270), [Plan Region creation guide](https://help.autodesk.com/cloudhelp/2024/ENU/RevitLT-DocumentPresent/files/GUID-594B7B97-0D59-4B03-9544-E403BD03BE48.htm).

## View filters

| Tool | What it does |
| --- | --- |
| `get_view_filters` | Lists applied filters in priority order, with visibility, enablement, line and fill overrides, transparency, and template control. |
| `set_view_filters` | Creates rule-based or selection-based filters and edits their view-specific graphics in one transaction. |
| `set_view_filter_order` | Sets the priority of the applied filters while preserving their graphics, visibility, and enabled state. |
| `remove_view_filters` | Detaches filters from the target view. The project definitions are available for reuse. |
| `get_graphics_catalog` | Lists line and fill pattern IDs, drafting/model targets and, optionally, category and subcategory IDs. |
| `get_view_graphics` and `set_view_graphics` | Inspect and edit visual style, detail level, workset visibility, and category and individual element graphics. |
| `find_hidden_view_elements` | Finds elements individually hidden in a view by category and reports their levels and coordinates where available. |
| `get_canvas_theme` and `set_canvas_theme` | Read or set the light or dark Revit drawing canvas for the session. |
| `export_view_preview` | Exports a view or sheet to a local PNG and returns its path for inspection. |

Use `get_model_context` for the document ID and active view ID. `prepare_revit_call` also accepts a named view. To apply an existing project filter, pass its `filter_id`. For a new rule-based definition, pass a `name` and one or more categories. Omit `text_rule` to select the entire category. Use `comments`, `mark` or `type_comments` with `equals_any` for exact case-insensitive text matching. For a selection-based filter, pass a `name` and `element_ids` for the exact host elements. If a same-named definition differs, choose a different name or apply the existing definition by ID.

For a plan with tray and fitting Comments populated as `LV`, `CC` and `FO`, use these entries in `set_view_filters`:

```json
{
  "filters": [
    {
      "name": "Cable ladders - LV and CC",
      "categories": ["OST_CableTray", "OST_CableTrayFitting"],
      "text_rule": {"parameter": "comments", "equals_any": ["LV", "CC"]},
      "settings": {"visible": true, "enabled": true, "line_color_rgb": [255, 0, 255]}
    },
    {
      "name": "Fiber optic cable trays",
      "categories": ["OST_CableTray", "OST_CableTrayFitting"],
      "text_rule": {"parameter": "comments", "equals_any": ["FO"]},
      "settings": {"visible": true, "enabled": true, "line_color_rgb": [0, 0, 255]}
    },
    {
      "name": "Architectural walls - halftone",
      "categories": ["OST_Walls"],
      "settings": {"visible": true, "enabled": true, "halftone": true}
    }
  ]
}
```

New filters are appended in the order supplied. When troubleshooting overlapping rules, check the applied order and the view's template. For walls in a linked model, the link must use the host view's filters for the wall override to appear. [Autodesk's view filter guide](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-DocumentPresent/files/GUID-145815E2-5699-40FE-A358-FFC739DB7C46.htm), [Revit link visibility settings](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-Collaborate/files/GUID-EF55F884-91E4-44DB-9702-97A8D213A279.htm).

### Projection, cut, and visibility controls

Use `projection_line` and `cut_line` to set separate colors, patterns, and weights. Use `surface_foreground`, `surface_background`, `cut_foreground`, and `cut_background` for the four independent fill layers. Fill overrides use drafting patterns. Each fill layer also has its own visibility setting. For a fire escape route filter that uses the PDF's solid teal surface fill, supply the following settings with its filter ID.

```json
{
  "visible": true,
  "enabled": true,
  "transparency": 0,
  "surface_foreground": {"visible": true, "pattern_id": "solid", "color_rgb": [0, 121, 121]},
  "projection_line": {"color_rgb": [0, 121, 121], "pattern_id": "solid"}
}
```

Omitted settings retain their existing values. Use `"default"` to clear an individual color or pattern override and `0` to clear line weight or transparency. Use `reset_graphics` to start from Revit defaults for the graphics of that target. Supply the complete applied filter ID list to `set_view_filter_order`, from highest to lowest priority. [Autodesk's applied filter settings](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-DocumentPresent/files/GUID-FA7B0AD9-4F0F-4405-9DF7-35D30D7CBE7B.htm), [fill pattern graphics](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-Customize/files/GUID-456EE9E0-B4C2-45B0-93DA-986625E1CB53.htm).

If the tray filter is enabled and the geometry is missing, use `find_hidden_view_elements` for `OST_CableTray` and `OST_CableTrayFitting`. With the relevant IDs, use `set_view_graphics` to set `elements[].visible` to `true`. Inspect category, workset, temporary hide, and view range settings separately. `export_view_preview` provides a Revit-rendered image for comparison without desktop access. [Autodesk's visibility and graphics overview](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-DocumentPresent/files/GUID-A2FC119B-51D7-4C2E-84ED-CD51983EC532.htm).

### Linked model display

Use `get_current_view_elements` with category `RVT Links` to find the host link instance ID. `get_view_link_display` reads the effective display mode for that instance in the target view, including any settings inherited from the link type. These tools use the link graphics API available in Revit 2024.1 and later.

Use `set_link_display_by_host_view` to switch an instance from **By Linked View** to **By Host View**. The link then inherits the host view's filters and its other visibility/graphics settings. For a link with **Custom** display settings, open **Visibility/Graphics → Revit Links → Display Settings → Basics** and set **View filters** to **By host view** to preserve the other custom settings. [Autodesk's linked model display guide](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-Collaborate/files/GUID-A39798E1-7567-40EC-9D52-77CDF1B0EA43.htm), [custom display settings](https://help.autodesk.com/cloudhelp/2024/ENU/Revit-Collaborate/files/GUID-7F9837F6-EBC1-4493-AFD7-0604EEE4B8DF.htm).

`set_link_view_filters_by_host_view` requests **only** View Filters inheritance. It accepts `document_id`, `view_id`, `link_instance_id`, and `operation_id`. In this Revit 2024 build, Custom and By Linked View settings return an `unsupported_capability` error without any override writes. An already-effective By Host View setting returns a verified no-op through the normal transaction/receipt path. It never changes the overall display mode, materializes an inherited Custom type override, or invokes UI automation.

`get_view_link_display` now reports `display.view_filter_inheritance`, its source (`instance`, `link_type`, or `default`), and API capability flags. Custom inheritance is **null** with status `not_exposed_by_api` on Revit 2024; null does not mean None or By Host View. See [the contract, version evidence, and verification limits](docs/link-view-filters.md). The DLL must be rebuilt and loaded by restarting Revit; restart the MCP server to refresh its tool catalog.

`get_link_display_flags` reports capability information for the **RVT Links Underlay and Halftone checkboxes**. On the installed Revit 2024 API, both values and their inheritance sources are `null` with `not_exposed_by_api` status. `get_view_link_display` includes the same `flags` and capability fields. These are not the element-level Halftone override or the floor plan's Underlay range.

`set_link_display_flags` accepts `underlay`, `halftone`, or both, plus the host document, view, link instance and operation IDs. **This is a guarded request endpoint, not a working checkbox writer:** the current build returns `unsupported_capability` without changing any settings. It does not enable a tool-only replacement for the RVT Links checkboxes. [API evidence, request examples, and preservation tests](docs/link-display-flags.md).

## Test the build

Run the automated suite from the repository root with `py -3 -m unittest discover -s tests`. It checks tool contracts and bridge behaviour without opening a Revit project.

For live placement checks, open a **disposable, writable Revit project**. These commands create elements in it. Replace the title and level with the exact names from `get_model_context`.

| Live check | Project setup | PowerShell command |
| --- | --- | --- |
| Create and inspect rooms, annotations, dimensions, grids and solids | Start with a blank architectural test project with a floor plan named for its level. | `py -3 tests/live_smoke.py "Project title" "Level 1"` |
| Place a sloped beam and a brace, check their endpoints and beam rotation | Load a Structural Framing family that supports cross-section rotation. | `py -3 tests/live_smoke.py "Project title" "Level 1" --framing` |
| Route a tray around a horizontal turn and a conduit through a vertical bend | Configure cable tray and conduit types with compatible elbow families and sizes. | `py -3 tests/live_smoke.py "Project title" "Level 1" --electrical` |
| Apply, read back and detach wall and cable tray filters | Start with a disposable project and a floor plan with editable V/G Overrides Filters. | `py -3 tests/live_smoke.py "Project title" "Level 1" --view-filters` |

## Troubleshooting

- **Python is missing.** Install Python with the Windows launcher, check `py -3 --version` in a new PowerShell window, and restart Claude Desktop.
- **Revit Modeler can't connect.** Confirm Revit 2024 is open with a project, both apps use the same Windows account, and the add-in files are in the locations above.
- **MCP tools appear, but model reads fail.** The Python server is running, but its Revit pipe may be busy or the add-in may be unavailable. Finish any Revit modal dialog and retry. If the pipe stays busy, save or close your model as appropriate and restart Revit to load the current DLL.
- **Some tools fail after an update.** Close Revit and replace the DLL and manifest. Remove the previous Revit Modeler extension in Claude Desktop and install the matching bundle. Use files supplied together.
- **Revit reports a missing DLL named `revit-mcp-plugin.dll`.** If your organization no longer uses that older plugin, ask IT to disable `revit-mcp-plugin.addin` in `C:\ProgramData\Autodesk\Revit\Addins\2024`. Keep `RevitModeler.addin` in place for Revit Modeler.
