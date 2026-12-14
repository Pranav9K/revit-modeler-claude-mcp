using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitModeler
{
    // Commands formerly sent to an unavailable localhost HTTP bridge.
    internal static partial class NativeCommands
    {
        static readonly string[] Names = { "ping", "list_commands", "get_document_info", "get_current_view_info",
            "get_current_view_elements", "get_selected_elements", "get_levels", "get_grids", "get_wall_types",
            "get_floor_types", "get_family_types", "get_element", "get_element_parameters", "search_elements",
            "query_elements", "get_bulk_parameters", "get_element_grid_locations", "get_view_tags",
            "create_walls", "create_floors", "create_levels", "create_grids", "place_family_instances",
            "set_parameters", "delete_elements", "move_elements", "select_elements", "show_message" };
        internal static bool Supports(string name) { return Names.Contains(name); }
        static object Get(IDictionary<string, object> a, string k) { object v; return a.TryGetValue(k, out v) ? v : null; }
        static string Text(object value) { return value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture); }
        static double Num(object value) { double n = Convert.ToDouble(value, CultureInfo.InvariantCulture); if (double.IsNaN(n) || double.IsInfinity(n)) throw new ArgumentException("Nonfinite coordinate."); return n; }
        static int Int(object value) { return Convert.ToInt32(value, CultureInfo.InvariantCulture); }
        static IDictionary<string, object> Map(object o) { var m = o as IDictionary<string, object>; if (m == null) throw new ArgumentException("Expected an object."); return m; }
        static IEnumerable<object> Items(object o) { var list = o as IEnumerable; if (list == null || o is string) throw new ArgumentException("Expected an array."); return list.Cast<object>(); }
        static ElementId EId(object value) { return new ElementId(Convert.ToInt64(value, CultureInfo.InvariantCulture)); }
        static double Scale(IDictionary<string, object> a)
        {
            switch ((Text(Get(a, "units")) ?? "ft").ToLowerInvariant())
            {
                case "ft": case "feet": case "foot": return 1;
                case "m": case "meter": case "meters": return 1 / 0.3048;
                case "mm": return 1 / 304.8;
                case "in": case "inch": case "inches": return 1 / 12.0;
                default: throw new ArgumentException("Unsupported length unit.");
            }
        }
        static string Name(Element e) { return e.Name ?? ""; }
        static object Info(Element e) { return new { id = e.Id.Value, name = Name(e), category = e.Category == null ? null : e.Category.Name, typeId = e.GetTypeId().Value }; }
        static Element Find(Document doc, object id) { var e = doc.GetElement(EId(id)); if (e == null) throw new ArgumentException("Element not found: " + id); return e; }
        static T Named<T>(Document doc, object id, object name) where T : Element
        {
            var all = new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>();
            T found = id != null ? all.FirstOrDefault(x => x.Id == EId(id)) : all.FirstOrDefault(x => x.Name == Text(name));
            if (found == null) throw new ArgumentException("Missing " + typeof(T).Name + ": " + (id ?? name));
            return found;
        }
        static Level LevelFor(Document doc, IDictionary<string, object> item, IDictionary<string, object> args)
        {
            var id = Get(item, "levelId") ?? Get(args, "levelId");
            var name = Get(item, "level") ?? Get(args, "level");
            if (id == null && name == null)
            {
                var first = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(x => x.Elevation).FirstOrDefault();
                if (first == null) throw new ArgumentException("Project has no level.");
                return first;
            }
            return Named<Level>(doc, id, name);
        }
        static ICollection<ElementId> Ids(IDictionary<string, object> args)
        {
            var values = Get(args, "elementIds") ?? Get(args, "ids");
            return values != null ? Items(values).Select(EId).ToList() : new List<ElementId> { EId(Get(args, "elementId")) };
        }
        static object Parameters(Element e)
        {
            return e.Parameters.Cast<Parameter>().Where(p => p.Definition != null).Select(p => new {
                name = p.Definition.Name, storageType = p.StorageType.ToString(), value = p.AsValueString() ??
                    (p.StorageType == StorageType.String ? p.AsString() : p.StorageType == StorageType.Integer ? Text(p.AsInteger()) :
                    p.StorageType == StorageType.Double ? Text(p.AsDouble()) : p.StorageType == StorageType.ElementId ? Text(p.AsElementId().Value) : null),
                isReadOnly = p.IsReadOnly
            }).ToArray();
        }
        static object Read(UIApplication app, Document doc, string tool, IDictionary<string, object> args)
        {
            var view = app.ActiveUIDocument.ActiveView;
            switch (tool)
            {
                case "ping": return new { status = "ok", revitVersion = app.Application.VersionNumber, document = doc.Title };
                case "list_commands": return Names;
                case "get_document_info": return new { title = doc.Title, path = doc.PathName, isReadOnly = doc.IsReadOnly, isFamilyDocument = doc.IsFamilyDocument, activeView = view.Name, activeViewId = view.Id.Value };
                case "get_current_view_info": return new { id = view.Id.Value, name = view.Name, viewType = view.ViewType.ToString(), scale = view.Scale };
                case "get_selected_elements": return app.ActiveUIDocument.Selection.GetElementIds().Select(doc.GetElement).Where(e => e != null).Select(Info).ToArray();
                case "get_current_view_elements": return Filter(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType(), args).Select(Info).ToArray();
                case "get_levels": return new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>().OrderBy(l => l.Elevation).Select(l => new { id = l.Id.Value, name = l.Name, elevation = l.Elevation / Scale(args) }).ToArray();
                case "get_grids": return Grids(doc).Select(GridGeometry).ToArray();
                case "query_elements": return QueryElements(doc, args);
                case "get_bulk_parameters": return BulkParameters(doc, args);
                case "get_element_grid_locations": return GridLocations(doc, args);
                case "get_view_tags": return ViewTags(doc, view, args);
                case "get_wall_types": return new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().Select(t => new { id = t.Id.Value, name = t.Name, familyName = t.FamilyName, kind = t.Kind.ToString(), width = t.Width }).ToArray();
                case "get_floor_types": return new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().Select(Info).ToArray();
                case "get_family_types": return Filter(new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)), args, "search").OfType<FamilySymbol>().Select(t => new { id = t.Id.Value, name = t.Name, familyName = t.FamilyName, category = t.Category == null ? null : t.Category.Name }).ToArray();
                case "get_element": return Info(Find(doc, Get(args, "elementId")));
                case "get_element_parameters": return Parameters(Find(doc, Get(args, "elementId")));
                case "search_elements": return Filter(new FilteredElementCollector(doc).WhereElementIsNotElementType(), args, "nameContains").Select(Info).ToArray();
                default: throw new ArgumentException("Unknown read command: " + tool);
            }
        }
        static IEnumerable<Element> Filter(IEnumerable<Element> all, IDictionary<string, object> args, string nameKey = null)
        {
            var category = Text(Get(args, "category"));
            if (category != null) all = all.Where(e => e.Category != null && e.Category.Name.Equals(category, StringComparison.OrdinalIgnoreCase));
            if (nameKey != null && Get(args, nameKey) != null)
                all = all.Where(e => Name(e).IndexOf(Text(Get(args, nameKey)), StringComparison.OrdinalIgnoreCase) >= 0);
            return all.Take(Get(args, "limit") == null ? 100 : Math.Min(1000, Int(Get(args, "limit"))));
        }
        static XYZ XY(IDictionary<string, object> a, double scale, double z = 0) { return new XYZ(Num(Get(a,"x"))*scale, Num(Get(a,"y"))*scale, z); }
        static Line Segment(IDictionary<string, object> a, double scale) { return Line.CreateBound(new XYZ(Num(Get(a,"x1"))*scale,Num(Get(a,"y1"))*scale,0),new XYZ(Num(Get(a,"x2"))*scale,Num(Get(a,"y2"))*scale,0)); }
        static object Write(Document doc, string tool, IDictionary<string, object> args)
        {
            double scale = Scale(args);
            var made = new List<long>();
            if (tool == "create_levels") foreach (var entry in Items(Get(args, "levels")))
            {
                var a = Map(entry); var level = Level.Create(doc, Num(Get(a, "elevation")) * scale);
                if (Get(a, "name") != null) level.Name = Text(Get(a, "name")); made.Add(level.Id.Value);
            }
            else if (tool == "create_grids") foreach (var entry in Items(Get(args, "grids")))
            {
                var a = Map(entry); var grid = Grid.Create(doc, Segment(a, scale));
                if (Get(a, "name") != null) grid.Name = Text(Get(a, "name")); made.Add(grid.Id.Value);
            }
            else if (tool == "create_walls") foreach (var entry in Items(Get(args, "walls")))
            {
                var a = Map(entry); var level = LevelFor(doc, a, args);
                var typeName = Get(a, "wallType") ?? Get(args, "wallType");
                var wt = typeName == null ? new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>().First(t => t.Kind == WallKind.Basic) : Named<WallType>(doc, null, typeName);
                double height = Get(a, "height") == null ? 10 : Num(Get(a, "height")) * scale;
                bool structural = Equals(Get(a, "structural"), true);
                var wall = Wall.Create(doc, Segment(a, scale), wt.Id, level.Id, height, 0,
                    flip: false, structural: structural);
                made.Add(wall.Id.Value);
            }
            else if (tool == "create_floors") foreach (var entry in Items(Get(args, "floors")))
            {
                var a = Map(entry); var level = LevelFor(doc, a, args);
                var typeName = Get(a, "floorType") ?? Get(args, "floorType");
                var ft = typeName == null ? new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().First() : Named<FloorType>(doc, null, typeName);
                var points = Items(Get(a, "points")).Select(p => XY(Map(p), scale)).ToList();
                var loop = new CurveLoop();
                for (int i=0;i<points.Count;i++) loop.Append(Line.CreateBound(points[i],points[(i+1)%points.Count]));
                made.Add(Floor.Create(doc, new List<CurveLoop> { loop }, ft.Id, level.Id).Id.Value);
            }
            else if (tool == "place_family_instances") foreach (var entry in Items(Get(args, "instances")))
            {
                var a = Map(entry); var level = LevelFor(doc, a, args);
                var typeId = Get(a, "typeId"); var typeName = Get(a,"typeName") ?? Get(a,"familyType") ?? Get(args,"familyType");
                var symbols = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>();
                var symbol = typeId != null ? symbols.FirstOrDefault(t => t.Id == EId(typeId)) : symbols.FirstOrDefault(t => t.Name == Text(typeName) &&
                    ((Get(a,"familyName") ?? Get(args,"familyName")) == null || t.FamilyName == Text(Get(a,"familyName") ?? Get(args,"familyName"))));
                if (symbol == null) throw new ArgumentException("Family type not found: " + (typeId ?? typeName));
                if (!symbol.IsActive) { symbol.Activate(); doc.Regenerate(); }
                XYZ point = XY(a, scale, Get(a,"z") == null ? level.Elevation : Num(Get(a,"z"))*scale);
                var instance = doc.Create.NewFamilyInstance(point, symbol, level, Autodesk.Revit.DB.Structure.StructuralType.NonStructural);
                if (Get(a,"rotationDegrees") != null) ElementTransformUtils.RotateElement(doc,instance.Id,Line.CreateUnbound(point,XYZ.BasisZ),Num(Get(a,"rotationDegrees"))*Math.PI/180);
                made.Add(instance.Id.Value);
            }
            else if (tool == "delete_elements") { foreach (var id in Ids(args)) Find(doc,id.Value); made.AddRange(doc.Delete(Ids(args)).Select(i => i.Value)); }
            else if (tool == "move_elements")
            {
                foreach (var id in Ids(args)) Find(doc,id.Value);
                var vector = new XYZ((Get(args,"dx") == null ? 0 : Num(Get(args,"dx")))*scale,(Get(args,"dy") == null ? 0 : Num(Get(args,"dy")))*scale,(Get(args,"dz") == null ? 0 : Num(Get(args,"dz")))*scale);
                ElementTransformUtils.MoveElements(doc,Ids(args),vector); made.AddRange(Ids(args).Select(i=>i.Value));
            }
            else if (tool == "set_parameters") foreach (var entry in Items(Get(args,"updates")))
            {
                var a = Map(entry); var e = Find(doc,Get(a,"elementId")); var p = e.LookupParameter(Text(Get(a,"name")));
                if (p == null || p.IsReadOnly) throw new ArgumentException("Missing or read-only parameter: " + Get(a,"name"));
                var value = Get(a,"value");
                if (p.StorageType == StorageType.String) p.Set(Text(value));
                else if (p.StorageType == StorageType.Integer) p.Set(value is bool ? ((bool)value ? 1:0) : Int(value));
                else if (p.StorageType == StorageType.Double) p.Set(Num(value));
                else if (p.StorageType == StorageType.ElementId) p.Set(EId(value));
                else throw new ArgumentException("Unsupported parameter storage type.");
                made.Add(e.Id.Value);
            }
            else throw new ArgumentException("Unknown write command: " + tool);
            return new { elementIds = made.ToArray(), count = made.Count };
        }
        internal static object Execute(UIApplication app, string tool, Dictionary<string, object> args)
        {
            var uidoc = app.ActiveUIDocument;
            if (uidoc == null) throw new InvalidOperationException("Open a Revit project first.");
            var doc = uidoc.Document;
            if (tool == "select_elements") { var ids = Ids(args); foreach(var id in ids) Find(doc,id.Value); uidoc.Selection.SetElementIds(ids); return new { selected = ids.Select(i => i.Value).ToArray() }; }
            if (tool == "show_message") { TaskDialog.Show("Revit Modeler",Text(Get(args,"message")) ?? ""); return new { shown = true }; }
            if (!new [] { "create_walls","create_floors","create_levels","create_grids","place_family_instances","set_parameters","delete_elements","move_elements" }.Contains(tool))
                return Read(app,doc,tool,args);
            if (doc.IsReadOnly || doc.IsFamilyDocument || doc.IsModifiable) throw new InvalidOperationException("Open a writable project and finish the current edit mode.");
            using (var tx = new Transaction(doc,"Modeler: " + tool.Replace('_',' ')))
            {
                tx.Start();
                object result = Write(doc,tool,args);
                if (tx.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit rolled back the operation.");
                return result;
            }
        }
    }
}
