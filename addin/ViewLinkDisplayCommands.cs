using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static class ViewLinkDisplayCommands
    {
        sealed class LinkDisplay
        {
            public string display_mode { get; set; }
            public string settings_source { get; set; }
            public string linked_view_id { get; set; }
            public string view_filter_inheritance { get; set; }
            public string view_filter_inheritance_source { get; set; }
            public string view_filter_inheritance_status { get; set; }
        }

        static RevitLinkInstance Link(Document doc, Dictionary<string, object> args)
        {
            var link = ModelCommands.GetById(doc, ModelCommands.Str(args, "link_instance_id")) as RevitLinkInstance;
            if (link == null) throw new ArgumentException("Supply a host Revit link instance ID.");
            return link;
        }

        static LinkDisplay Snapshot(View view, RevitLinkInstance link)
        {
            using (var instanceSettings = view.GetLinkOverrides(link.Id))
            {
                if (instanceSettings != null) return Display(instanceSettings, "instance");
            }
            using (var typeSettings = view.GetLinkOverrides(link.GetTypeId()))
                return Display(typeSettings, "link_type");
        }

        static LinkDisplay Display(RevitLinkGraphicsSettings settings, string source)
        {
            string sourceName = settings == null ? "default" : source;
            string mode = settings == null ? "ByHostView" : settings.LinkVisibilityType.ToString();
            ElementId linkedViewId = settings == null ? ElementId.InvalidElementId : settings.LinkedViewId;
            // Revit 2024 exposes no ViewFilterType. Only the two non-Custom modes
            // determine inheritance. Never report an invented value for Custom.
            bool known = mode == "ByHostView" || mode == "ByLinkView";
            return new LinkDisplay {
                display_mode = mode, settings_source = sourceName,
                linked_view_id = linkedViewId == ElementId.InvalidElementId ? null :
                    linkedViewId.Value.ToString(CultureInfo.InvariantCulture),
                view_filter_inheritance = known ? mode : null,
                view_filter_inheritance_source = sourceName,
                view_filter_inheritance_status = known ? "inferred_from_display_mode" : "not_exposed_by_api"
            };
        }

        static object Capability(Document doc)
        {
            return new {
                revit_version = doc.Application.VersionNumber, revit_build = doc.Application.VersionBuild,
                independent_view_filters_write_supported = false,
                custom_view_filters_read_supported = false,
                link_underlay_read_supported = false, link_underlay_write_supported = false,
                link_halftone_read_supported = false, link_halftone_write_supported = false,
                link_flags_reason = "The Revit 2024 public API does not expose the RVT Links Underlay or Halftone checkboxes. " +
                    "Element OverrideGraphicSettings.Halftone is a separate override, not the link checkbox or its effective value.",
                reason = "This add-in targets Revit 2024. Its public API has no ViewFilterType and cannot write Custom link overrides. " +
                    "Later APIs require a separately built and preservation-tested adapter; none is enabled here."
            };
        }

        static object UnavailableFlag()
        {
            // Neither a missing instance override nor ByHostView proves that a
            // checkbox is false. Do not borrow the display-settings source.
            return new { value = (bool?)null, source = (string)null, status = "not_exposed_by_api" };
        }

        static object Flags()
        {
            return new { underlay = UnavailableFlag(), halftone = UnavailableFlag() };
        }

        internal static object GetFlags(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            var link = Link(doc, args);
            return new {
                document_id = ModelCommands.Str(args, "document_id"),
                view_id = ModelCommands.Id(view), view_name = view.Name,
                link_instance_id = ModelCommands.Id(link), link_name = link.Name,
                loaded = link.GetLinkDocument() != null,
                controlled_by_template = ViewFilterCommands.TemplateControlsGraphics(doc, view, BuiltInParameter.VIS_GRAPHICS_RVT_LINKS),
                flags = Flags(), display = Snapshot(view, link), capabilities = Capability(doc)
            };
        }

        internal static object SetFlags(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            var link = Link(doc, args);
            var requested = new Dictionary<string, bool>();
            foreach (string field in new[] { "underlay", "halftone" })
            {
                object value;
                if (!args.TryGetValue(field, out value)) continue;
                if (!(value is bool)) throw new ArgumentException(field + " must be a boolean.");
                requested.Add(field, (bool)value);
            }
            if (requested.Count == 0) throw new ArgumentException("Supply underlay, halftone, or both.");
            if (ViewFilterCommands.TemplateControlsGraphics(doc, view, BuiltInParameter.VIS_GRAPHICS_RVT_LINKS))
                throw new InvalidOperationException("The assigned view template controls V/G Overrides RVT Links. No settings were changed.");

            var before = new { flags = Flags(), display = Snapshot(view, link) };
            // Do not substitute element halftone, floor-plan underlay ranges,
            // transparency, SetLinkOverrides, or a partial Custom-settings copy.
            // No writable adapter is enabled, even on an untested newer runtime.
            throw new NotSupportedException(new JavaScriptSerializer().Serialize(new {
                code = "unsupported_capability", capability = "link_display_flags",
                message = "Cannot read or change the RVT Links Underlay/Halftone checkboxes through this Revit 2024 public API. " +
                    "No settings were written. This tool does not use UI automation or substitute element overrides.",
                document_id = ModelCommands.Str(args, "document_id"), view_id = ModelCommands.Id(view),
                link_instance_id = ModelCommands.Id(link), operation_id = ModelCommands.Str(args, "operation_id"),
                requested, committed = false, changed = false, before, after = before,
                unrelated_effective_settings_preserved = true, preservation_basis = "no_settings_written",
                capabilities = Capability(doc)
            }));
        }

        internal static object Get(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            var link = Link(doc, args);
            return new {
                document_id = ModelCommands.Str(args, "document_id"),
                view_id = ModelCommands.Id(view), view_name = view.Name,
                link_instance_id = ModelCommands.Id(link), link_name = link.Name,
                loaded = link.GetLinkDocument() != null,
                controlled_by_template = ViewFilterCommands.TemplateControlsGraphics(doc, view, BuiltInParameter.VIS_GRAPHICS_RVT_LINKS),
                display = Snapshot(view, link), flags = Flags(), capabilities = Capability(doc)
            };
        }

        internal static object UseHostViewFilters(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            var link = Link(doc, args);
            var before = Snapshot(view, link);
            if (ViewFilterCommands.TemplateControlsGraphics(doc, view, BuiltInParameter.VIS_GRAPHICS_RVT_LINKS))
                throw new InvalidOperationException("The assigned view template controls V/G Overrides RVT Links, including View Filters. " +
                    "The template and link settings were not changed.");

            // Deliberately no SetLinkOverrides, new settings object, or reflection
            // setter here. Revit 2024 cannot round-trip opaque Custom category and
            // Basics settings. In particular, inheriting from a type must NOT create
            // an instance override from the two properties this API can read.
            if (before.view_filter_inheritance != "ByHostView")
                throw new NotSupportedException(new JavaScriptSerializer().Serialize(new {
                    code = "unsupported_capability", capability = "link_view_filters_inheritance",
                    message = "Cannot independently read/write Custom link View Filters while preserving all effective settings with this Revit 2024 add-in. " +
                        "No link override was written and the overall display mode was not changed.",
                    document_id = ModelCommands.Str(args, "document_id"), view_id = ModelCommands.Id(view),
                    link_instance_id = ModelCommands.Id(link), operation_id = ModelCommands.Str(args, "operation_id"),
                    committed = false, changed = false, before, after = before,
                    unrelated_effective_settings_preserved = true, preservation_basis = "no_settings_written",
                    capabilities = Capability(doc)
                }));

            // Run inside ModelCommands' one transaction and operation receipt path.
            // An already-effective host setting needs no instance override, even if
            // it is inherited. Re-read before allowing the transaction to commit.
            var after = Snapshot(view, link);
            if (after.view_filter_inheritance != "ByHostView" || after.display_mode != before.display_mode ||
                after.linked_view_id != before.linked_view_id || after.settings_source != before.settings_source)
                throw new InvalidOperationException("Link settings changed during verification. The operation was rolled back.");
            return new {
                document_id = ModelCommands.Str(args, "document_id"), view_id = ModelCommands.Id(view),
                link_instance_id = ModelCommands.Id(link), changed = false, before, after,
                unrelated_effective_settings_preserved = true, preservation_basis = "no_settings_written",
                capabilities = Capability(doc)
            };
        }

        internal static object UseHostView(Document doc, Dictionary<string, object> args)
        {
            var view = ViewFilterCommands.GraphicsView(doc, args);
            var link = Link(doc, args);
            var before = Snapshot(view, link);
            if (before.display_mode == "ByHostView")
                return new { view_id = ModelCommands.Id(view), link_instance_id = ModelCommands.Id(link),
                    changed = false, before, after = before };
            if (ViewFilterCommands.TemplateControlsGraphics(doc, view, BuiltInParameter.VIS_GRAPHICS_RVT_LINKS))
                throw new InvalidOperationException("The assigned view template controls V/G Overrides RVT Links for this view.");
            if (before.display_mode != "ByLinkView")
                throw new InvalidOperationException("Use Revit's RVT Link Display Settings to change View Filters to By Host View while preserving the link's custom display settings.");

            using (var settings = new RevitLinkGraphicsSettings { LinkVisibilityType = LinkVisibility.ByHostView })
                view.SetLinkOverrides(link.Id, settings);
            var after = Snapshot(view, link);
            if (after.display_mode != "ByHostView")
                throw new InvalidOperationException("Revit did not apply By Host View to the selected link instance.");
            return new { view_id = ModelCommands.Id(view), link_instance_id = ModelCommands.Id(link),
                changed = true, before, after };
        }
    }
}
