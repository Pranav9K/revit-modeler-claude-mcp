using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitModeler
{
    internal static partial class NativeCommands
    {
        internal static XYZ ModelLocation(Element element)
        {
            var point = element.Location as LocationPoint;
            if (point != null) return point.Point;
            var location = element.Location as LocationCurve;
            if (location != null && location.Curve != null && location.Curve.IsBound)
                return location.Curve.Evaluate(0.5, true);
            var bounds = element.get_BoundingBox(null);
            return bounds == null ? null : bounds.Transform.OfPoint((bounds.Min + bounds.Max) * 0.5);
        }

        static double[] CoordinatesOrNull(XYZ point)
        {
            return point == null ? null : LinkedRoomCommands.Coordinates(point);
        }

        internal static string LevelName(Element element)
        {
            var level = element.Document.GetElement(element.LevelId) as Level;
            if (level != null) return level.Name;
            foreach (var key in new[] { BuiltInParameter.SCHEDULE_LEVEL_PARAM,
                BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM })
            {
                var p = element.get_Parameter(key);
                if (p == null || p.StorageType != StorageType.ElementId || !p.HasValue) continue;
                level = element.Document.GetElement(p.AsElementId()) as Level;
                if (level != null) return level.Name;
            }
            return null;
        }

        // An unset instance parameter takes precedence over a populated type parameter.
        static IList<Parameter> NamedParameters(Element element, ElementType type, string name)
        {
            var found = element.GetParameters(name);
            return found.Count == 0 && type != null ? type.GetParameters(name) : found;
        }

        static string DisplayValue(Parameter p)
        {
            if (!p.HasValue) return null;
            switch (p.StorageType)
            {
                case StorageType.String: return p.AsString();
                case StorageType.Integer: return p.AsValueString() ?? Text(p.AsInteger());
                case StorageType.Double: return p.AsValueString() ?? Text(p.AsDouble());
                case StorageType.ElementId:
                    var id = p.AsElementId();
                    return id == ElementId.InvalidElementId ? null : p.AsValueString() ?? Text(id.Value);
                default: return null;
            }
        }

        static string[] RequestedParameters(IDictionary<string, object> args)
        {
            return args.ContainsKey("parameters") ? Items(args["parameters"]).Select(Text).Distinct().ToArray()
                : new string[0];
        }

        static object ProjectParameters(Element element, ElementType type, string[] names)
        {
            var values = new Dictionary<string, object>();
            foreach (string name in names)
            {
                var found = NamedParameters(element, type, name);
                if (found.Count == 1) values[name] = DisplayValue(found[0]);
                if (found.Count > 1) values[name] = new { error = "ambiguous_parameter" };
            }
            return values;
        }

        static object BulkParameters(Document doc, IDictionary<string, object> args)
        {
            var names = RequestedParameters(args);
            var rows = new List<object>();
            foreach (var id in Items(args["element_ids"]).Select(EId))
            {
                var element = doc.GetElement(id);
                if (element == null) rows.Add(new { id = id.Value, error = "element_not_found" });
                else rows.Add(new { id = id.Value, parameters = ProjectParameters(element,
                    doc.GetElement(element.GetTypeId()) as ElementType, names) });
            }
            return rows;
        }

        static bool ParameterMatches(Element element, ElementType type, string name, IDictionary<string, object> args)
        {
            var found = NamedParameters(element, type, name);
            if (found.Count == 0) return false;
            if (found.Count > 1) throw new ArgumentException("Ambiguous parameter " + name + " on element " + element.Id.Value);
            string actual = DisplayValue(found[0]);
            return args.ContainsKey("is_empty") ? string.IsNullOrWhiteSpace(actual) == (bool)args["is_empty"]
                : string.Equals(actual, (string)args["value"], StringComparison.Ordinal);
        }

        // Cursor is the last returned ID. Fetch one extra match to distinguish a full final page.
        static IEnumerable<ElementId> PageCandidates(FilteredElementCollector collector, IDictionary<string, object> args)
        {
            long after = Convert.ToInt64(Get(args, "after_id"), CultureInfo.InvariantCulture);
            return collector.ToElementIds().Where(id => id.Value > after).OrderBy(id => id.Value);
        }

        static object QueryElements(Document doc, IDictionary<string, object> args)
        {
            string family = Text(Get(args, "family")), category = Text(Get(args, "category"));
            string parameter = Text(Get(args, "parameter"));
            var names = RequestedParameters(args);
            int limit = Int(Get(args, "limit") ?? 100);
            var rows = new List<object>();
            long last = 0;
            var collector = new FilteredElementCollector(doc).WhereElementIsNotElementType();
            if (category != null)
            {
                var match = doc.Settings.Categories.Cast<Category>().FirstOrDefault(c =>
                    string.Equals(c.Name, category, StringComparison.OrdinalIgnoreCase));
                if (match == null) return new { rows, next_after_id = (long?)null };
                collector.OfCategoryId(match.Id);
            }
            foreach (var id in PageCandidates(collector, args))
            {
                var element = doc.GetElement(id);
                var type = doc.GetElement(element.GetTypeId()) as ElementType;
                if (family != null && (type == null || !string.Equals(type.FamilyName, family, StringComparison.OrdinalIgnoreCase))) continue;
                if (parameter != null && !ParameterMatches(element, type, parameter, args)) continue;
                if (rows.Count == limit) return new { rows, next_after_id = (long?)last };
                rows.Add(new { id = id.Value, family = type == null ? null : type.FamilyName,
                    type = type == null ? null : type.Name, level = LevelName(element),
                    xyz_m = CoordinatesOrNull(ModelLocation(element)), parameters = ProjectParameters(element, type, names) });
                last = id.Value;
            }
            return new { rows, next_after_id = (long?)null };
        }

        static object TagTarget(LinkElementId target)
        {
            if (target.LinkInstanceId != ElementId.InvalidElementId)
                return new { link_instance_id = target.LinkInstanceId.Value, element_id = target.LinkedElementId.Value };
            return new { element_id = target.HostElementId.Value };
        }

        static object[] SpatialTargets(SpatialElementTag tag)
        {
            var roomTag = tag as RoomTag;
            if (tag.IsOrphaned) return new object[0];
            if (roomTag != null) return new[] { TagTarget(roomTag.TaggedRoomId) };
            var spaceTag = tag as Autodesk.Revit.DB.Mechanical.SpaceTag;
            var areaTag = tag as AreaTag;
            Element target = spaceTag != null ? (Element)spaceTag.Space : areaTag == null ? null : areaTag.Area;
            return target == null ? new object[0] : new object[] { new { element_id = target.Id.Value } };
        }

        static object ViewTags(Document doc, View active, IDictionary<string, object> args)
        {
            var view = args.ContainsKey("view_id") ? doc.GetElement(EId(args["view_id"])) as View : active;
            if (view == null || view.IsTemplate || !FilteredElementCollector.IsViewValidForElementIteration(doc, view.Id))
                throw new ArgumentException("Choose a view that displays model elements.");
            var spatialTags = new ElementMulticategoryFilter(new[] { BuiltInCategory.OST_RoomTags,
                BuiltInCategory.OST_AreaTags, BuiltInCategory.OST_MEPSpaceTags });
            var collector = new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .WherePasses(new LogicalOrFilter(new ElementClassFilter(typeof(IndependentTag)), spatialTags));
            var rows = new List<object>();
            long last = 0;
            int limit = Int(Get(args, "limit") ?? 100);
            foreach (var id in PageCandidates(collector, args))
            {
                var element = doc.GetElement(id);
                var tag = element as IndependentTag;
                var spatial = element as SpatialElementTag;
                if (tag == null && spatial == null) continue;
                if (rows.Count == limit) return new { view_id = view.Id.Value, rows, next_after_id = (long?)last };
                string text = null;
                try { text = tag != null ? tag.TagText : spatial.TagText; }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException) { /* Revit cannot read this label. */ }
                rows.Add(new { id = id.Value, text,
                    head_xyz_m = LinkedRoomCommands.Coordinates(tag != null ? tag.TagHeadPosition : spatial.TagHeadPosition),
                    type_id = element.GetTypeId().Value,
                    targets = tag != null ? tag.GetTaggedElementIds().Select(TagTarget).ToArray() : SpatialTargets(spatial) });
                last = id.Value;
            }
            return new { view_id = view.Id.Value, rows, next_after_id = (long?)null };
        }
    }
}
