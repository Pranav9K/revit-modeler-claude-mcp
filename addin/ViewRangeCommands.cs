using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitModeler
{
    internal static class ViewRangeCommands
    {
        static readonly string[] PlaneNames = { "top", "cut_plane", "bottom", "view_depth" };
        static readonly PlanViewPlane[] Planes = { PlanViewPlane.TopClipPlane, PlanViewPlane.CutPlane,
            PlanViewPlane.BottomClipPlane, PlanViewPlane.ViewDepthPlane };

        static ViewPlan Plan(Document doc, Dictionary<string, object> args)
        {
            var view = ModelCommands.GetById(doc, ModelCommands.Str(args, "view_id")) as ViewPlan;
            if (view == null || view.IsTemplate || view.GenLevel == null ||
                (view.ViewType != ViewType.FloorPlan && view.ViewType != ViewType.CeilingPlan &&
                 view.ViewType != ViewType.EngineeringPlan))
                throw new ArgumentException("Choose an existing floor, ceiling or structural plan with an associated level.");
            return view;
        }

        static bool TemplateControlsRange(Document doc, ViewPlan view)
        {
            var template = doc.GetElement(view.ViewTemplateId) as View;
            var parameter = new ElementId(BuiltInParameter.PLAN_VIEW_RANGE);
            return template != null && template.GetTemplateParameterIds().Contains(parameter) &&
                !template.GetNonControlledTemplateParameterIds().Contains(parameter);
        }

        static string LevelReference(ElementId id)
        {
            if (id == PlanViewRange.Current) return "associated";
            if (id == PlanViewRange.LevelAbove) return "above";
            if (id == PlanViewRange.LevelBelow) return "below";
            if (id == PlanViewRange.Unlimited) return "unlimited";
            return id.Value.ToString(CultureInfo.InvariantCulture);
        }

        static ElementId LevelId(Document doc, string reference)
        {
            switch (reference)
            {
                case "associated": return PlanViewRange.Current;
                case "above": return PlanViewRange.LevelAbove;
                case "below": return PlanViewRange.LevelBelow;
                case "unlimited": return PlanViewRange.Unlimited;
            }
            var level = ModelCommands.GetById(doc, reference) as Level;
            if (level == null) throw new ArgumentException("level_id must identify a Level in the host project.");
            return level.Id;
        }

        static Dictionary<string, object> Snapshot(Document doc, ViewPlan view, PlanViewRange range)
        {
            var result = new Dictionary<string, object>();
            for (int i = 0; i < Planes.Length; i++)
            {
                ElementId id = range.GetLevelId(Planes[i]);
                var level = id == PlanViewRange.Current ? view.GenLevel : doc.GetElement(id) as Level;
                double offset = range.GetOffset(Planes[i]);
                result.Add(PlaneNames[i], new {
                    level_id = LevelReference(id), level_name = level == null ? null : level.Name,
                    offset_m = UnitUtils.ConvertFromInternalUnits(offset, UnitTypeId.Meters),
                    // Relative Above/Below and Unlimited remain explicit references. Revit resolves them.
                    elevation_m = level == null ? (double?)null : UnitUtils.ConvertFromInternalUnits(
                        level.ProjectElevation + offset, UnitTypeId.Meters)
                });
            }
            return result;
        }

        internal static object Get(Document doc, Dictionary<string, object> args)
        {
            var view = Plan(doc, args);
            using (var range = view.GetViewRange())
                return new {
                    view_id = ModelCommands.Id(view), view_name = view.Name, view_type = view.ViewType.ToString(),
                    associated_level_id = ModelCommands.Id(view.GenLevel), associated_level_name = view.GenLevel.Name,
                    template_id = view.ViewTemplateId == ElementId.InvalidElementId ? null :
                        view.ViewTemplateId.Value.ToString(CultureInfo.InvariantCulture),
                    controlled_by_template = TemplateControlsRange(doc, view), range = Snapshot(doc, view, range),
                    coordinate_system = "Host internal elevation in metres. Above/Below/Unlimited have no explicit elevation in this response."
                };
        }

        internal static object Set(Document doc, Dictionary<string, object> args)
        {
            var view = Plan(doc, args);
            if (TemplateControlsRange(doc, view))
                throw new InvalidOperationException("The assigned view template controls View Range. Make View Range editable for this view in Revit before retrying.");
            var changes = args["range"] as Dictionary<string, object>;
            if (changes == null || changes.Count == 0 || changes.Keys.Any(key => !PlaneNames.Contains(key)))
                throw new ArgumentException("Supply at least one of top, cut_plane, bottom or view_depth in range.");
            using (var range = view.GetViewRange())
            {
                var before = Snapshot(doc, view, range);
                for (int i = 0; i < Planes.Length; i++)
                {
                    object raw;
                    if (!changes.TryGetValue(PlaneNames[i], out raw)) continue;
                    var plane = raw as Dictionary<string, object>;
                    if (plane == null) throw new ArgumentException("Each plane must include level_id and offset_m.");
                    string reference = ModelCommands.Str(plane, "level_id");
                    object number;
                    if (!plane.TryGetValue("offset_m", out number) ||
                        !(number is int || number is long || number is double || number is decimal))
                        throw new ArgumentException("offset_m must be a finite number in metres.");
                    double offset = Convert.ToDouble(number, CultureInfo.InvariantCulture);
                    if (double.IsNaN(offset) || double.IsInfinity(offset) || Math.Abs(offset) > 10000)
                        throw new ArgumentException("offset_m must be between -10000 and 10000 metres.");
                    if (reference == "unlimited" && (Planes[i] == PlanViewPlane.CutPlane || offset != 0))
                        throw new ArgumentException("Unlimited requires offset_m 0 and a top, bottom or view_depth plane.");
                    range.SetLevelId(Planes[i], LevelId(doc, reference));
                    range.SetOffset(Planes[i], UnitUtils.ConvertToInternalUnits(offset, UnitTypeId.Meters));
                }
                var errors = view.CheckPlanViewRangeValidity(range);
                if (errors.Count != 0)
                    throw new ArgumentException("Invalid view range: " + string.Join(", ", errors.Select(e => e.ToString())));
                view.SetViewRange(range);
                doc.Regenerate();
                using (var applied = view.GetViewRange())
                    return new { view_id = ModelCommands.Id(view), changed_planes = changes.Keys.OrderBy(k => k).ToArray(),
                        before, after = Snapshot(doc, view, applied) };
            }
        }

        static Element Region(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var region = ModelCommands.GetById(doc, ModelCommands.Str(args, "region_id"));
            if (region.Category == null || region.Category.Id != new ElementId(BuiltInCategory.OST_PlanRegion) ||
                region.OwnerViewId != view.Id)
                throw new ArgumentException("Choose a plan region from get_plan_regions for the target view.");
            return region;
        }

        static object Bounds(Element region, View view)
        {
            var box = region.get_BoundingBox(view);
            if (box == null) return null;
            var corners = (from x in new[] { box.Min.X, box.Max.X }
                from y in new[] { box.Min.Y, box.Max.Y }
                from z in new[] { box.Min.Z, box.Max.Z }
                select box.Transform.OfPoint(new XYZ(x, y, z))).ToArray();
            return new {
                min_m = LinkedRoomCommands.Coordinates(new XYZ(corners.Min(p => p.X), corners.Min(p => p.Y), corners.Min(p => p.Z))),
                max_m = LinkedRoomCommands.Coordinates(new XYZ(corners.Max(p => p.X), corners.Max(p => p.Y), corners.Max(p => p.Z)))
            };
        }

        internal static object Regions(Document doc, Dictionary<string, object> args)
        {
            var view = Plan(doc, args);
            var regions = new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_PlanRegion)
                .WhereElementIsNotElementType().Where(e => e.OwnerViewId == view.Id).OrderBy(e => e.Id.Value)
                .Select(e => new { region_id = ModelCommands.Id(e), name = e.Name, view_id = ModelCommands.Id(view),
                    hidden = e.IsHidden(view), bounds = Bounds(e, view) }).ToArray();
            return new { view_id = ModelCommands.Id(view), count = regions.Length, regions,
                range_access = "revit_ui", boundary_access = "revit_ui",
                instructions = "Use open_plan_region_editor with action edit and a region_id to select a region. Edit its View Range in the Revit Properties palette and its boundary using shape handles."
            };
        }

        internal static object OpenRegionEditor(UIApplication app, Document doc, Dictionary<string, object> args)
        {
            var view = Plan(doc, args);
            string action = ModelCommands.Str(args, "action");
            if (action == "edit")
            {
                var region = Region(doc, view, args);
                app.ActiveUIDocument.ActiveView = view;
                app.ActiveUIDocument.Selection.SetElementIds(new[] { region.Id });
                return new { view_id = ModelCommands.Id(view), region_id = ModelCommands.Id(region),
                    status = "region_selected", requires_user_interaction = true,
                    instructions = "In Revit Properties, click Edit beside View Range and enter the levels and offsets. Drag the selected region's boundary shape handles to resize it."
                };
            }
            if (action != "create" || args.ContainsKey("region_id"))
                throw new ArgumentException("Use action create without region_id, or action edit with region_id.");
            app.ActiveUIDocument.ActiveView = view;
            var command = RevitCommandId.LookupPostableCommandId(PostableCommand.PlanRegion);
            if (!app.CanPostCommand(command))
                throw new InvalidOperationException("Revit cannot start Plan Region now. Finish the current Revit command or modal dialog and retry.");
            app.ActiveUIDocument.Selection.SetElementIds(new ElementId[0]);
            app.PostCommand(command);
            return new { view_id = ModelCommands.Id(view), status = "command_queued", requires_user_interaction = true,
                instructions = "In Revit, sketch the closed Plan Region boundary, edit View Range in Properties, then Finish Edit Mode. Call get_plan_regions after finishing to identify the created region."
            };
        }
    }
}
