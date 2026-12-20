using System;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;

namespace RevitModeler
{
    internal sealed partial class ModelCommands
    {
        static FilteredElementCollector TargetCollector(Document doc, string kind)
        {
            var c = new FilteredElementCollector(doc);
            switch (kind)
            {
                case "level": return c.OfClass(typeof(Level));
                case "view": return c.OfClass(typeof(View));
                case "floor_plan":
                case "plan_view": return c.OfClass(typeof(ViewPlan));
                case "element": return c.WhereElementIsNotElementType();
                case "family_type": return c.OfClass(typeof(FamilySymbol));
                case "framing_type": return c.OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_StructuralFraming);
                case "door_type": return c.OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_Doors);
                case "window_type": return c.OfClass(typeof(FamilySymbol)).OfCategory(BuiltInCategory.OST_Windows);
                case "column_type": return c.OfClass(typeof(FamilySymbol)).WherePasses(new ElementMulticategoryFilter(
                    new[] { BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns }));
                case "component_type": return c.OfClass(typeof(FamilySymbol)).WherePasses(new ElementMulticategoryFilter(
                    new[] { BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_Furniture, BuiltInCategory.OST_FurnitureSystems,
                        BuiltInCategory.OST_Casework, BuiltInCategory.OST_SpecialityEquipment }));
                case "floor_type": return c.OfClass(typeof(FloorType));
                case "ceiling_type": return c.OfClass(typeof(CeilingType));
                case "roof_type": return c.OfClass(typeof(RoofType));
                case "conduit_type": return c.OfClass(typeof(ConduitType));
                case "cable_tray_type": return c.OfClass(typeof(CableTrayType));
                default: throw new ArgumentException("Unknown target kind.");
            }
        }

        static object ResolveTarget(Document doc, Dictionary<string, object> args, string documentId)
        {
            string kind = Str(args, "kind"), query = Str(args, "name").Trim();
            string family = args.ContainsKey("family") ? Str(args, "family") : null;
            string category = args.ContainsKey("category") ? Str(args, "category") : null;
            string level = args.ContainsKey("level") ? Str(args, "level") : null;
            var rows = new List<object>();
            int count = 0;
            bool exact = false;
            using (var candidates = TargetCollector(doc, kind))
            foreach (var e in candidates)
            {
                var view = e as View;
                if (view != null && (view.IsTemplate || kind == "element")) continue;
                if (kind == "floor_plan" && view.ViewType != ViewType.FloorPlan) continue;
                if (kind == "plan_view" && (view.GenLevel == null || (view.ViewType != ViewType.FloorPlan &&
                    view.ViewType != ViewType.CeilingPlan && view.ViewType != ViewType.EngineeringPlan))) continue;
                if (kind == "framing_type" && !IsFramingType(e as FamilySymbol)) continue;
                string name = e.Name;
                if (string.IsNullOrEmpty(name) || name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0) continue;
                bool equal = string.Equals(name, query, StringComparison.OrdinalIgnoreCase);
                if (exact && !equal) continue;
                string cat = e.Category == null ? null : e.Category.Name;
                if (category != null && !string.Equals(cat, category, StringComparison.OrdinalIgnoreCase)) continue;
                var type = e as ElementType ?? doc.GetElement(e.GetTypeId()) as ElementType;
                string fam = type == null ? null : type.FamilyName;
                if (family != null && !string.Equals(fam, family, StringComparison.OrdinalIgnoreCase)) continue;
                var datum = e as Level;
                string lvl = datum != null ? name : view != null && view.GenLevel != null ? view.GenLevel.Name : NativeCommands.LevelName(e);
                if (level != null && !string.Equals(level, lvl, StringComparison.OrdinalIgnoreCase)) continue;
                // Exact matches supersede substring suggestions, even if found after the display limit.
                if (equal && !exact) { exact = true; count = 0; rows.Clear(); }
                count++;
                if (rows.Count < 10) rows.Add(new { id = Id(e), name, family = fam, category = cat, level = lvl,
                    view_type = view == null ? null : view.ViewType.ToString(),
                    elevation_m = datum == null ? (double?)null : LinkedRoomCommands.Metres(datum.ProjectElevation) });
            }
            string status = exact ? (count == 1 ? "resolved" : "ambiguous") : count > 0 ? "suggestions" : "not_found";
            return new { document_id = documentId, project = doc.Title, status, count, candidates = rows };
        }
    }
}
