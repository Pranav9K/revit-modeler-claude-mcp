using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace RevitModeler
{
    // Draw tools use existing project types. A failed size check throws inside the
    // caller's transaction, so Revit removes the attempted instance on rollback.
    internal static class DrawCommands
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static double M(double n) { return UnitUtils.ConvertToInternalUnits(n, UnitTypeId.Meters); }
        static double Metres(double n) { return UnitUtils.ConvertFromInternalUnits(n, UnitTypeId.Meters); }
        static string Id(Element e) { return e.Id.Value.ToString(Invariant); }
        static double N(Dictionary<string, object> args, string key, double min, double max)
        {
            var value = args[key];
            if (!(value is int || value is long || value is double || value is decimal))
                throw new ArgumentException(key + " must be numeric.");
            var n = Convert.ToDouble(value, Invariant);
            if (double.IsNaN(n) || double.IsInfinity(n) || n < min || n > max)
                throw new ArgumentException(key + " is outside the supported range.");
            return n;
        }
        static XYZ XY(object value, double z)
        {
            var xy = value as IList;
            if (xy == null || xy.Count != 2) throw new ArgumentException("Expected an XY coordinate pair.");
            var x = Convert.ToDouble(xy[0], Invariant);
            var y = Convert.ToDouble(xy[1], Invariant);
            if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y) ||
                Math.Abs(x) > 10000 || Math.Abs(y) > 10000)
                throw new ArgumentException("XY coordinate outside supported range.");
            return new XYZ(M(x), M(y), z);
        }
        static T ById<T>(Document doc, Dictionary<string, object> args, string key) where T : Element
        {
            long id;
            if (!long.TryParse(args[key] as string, NumberStyles.None, Invariant, out id) || id <= 0)
                throw new ArgumentException("Invalid " + key + ".");
            var element = doc.GetElement(new ElementId(id)) as T;
            if (element == null) throw new ArgumentException(key + " does not identify a " + typeof(T).Name + " in this document.");
            return element;
        }
        static bool Category(FamilySymbol symbol, params BuiltInCategory[] categories)
        {
            return symbol.Category != null && categories.Any(c => symbol.Category.Id == new ElementId(c));
        }
        internal static double? ParameterLength(Element element, params BuiltInParameter[] names)
        {
            foreach (var name in names)
            {
                var p = element.get_Parameter(name);
                if (p != null && p.StorageType == StorageType.Double && p.AsDouble() > 0) return Metres(p.AsDouble());
            }
            return null;
        }
        static double ThicknessMm(HostObjAttributes type)
        {
            var structure = type.GetCompoundStructure();
            if (structure == null || structure.GetWidth() <= 0)
                throw new ArgumentException("The loaded type has no measurable compound thickness. Choose another type.");
            return UnitUtils.ConvertFromInternalUnits(structure.GetWidth(), UnitTypeId.Millimeters);
        }
        static void Match(double actual, double requested, string dimension)
        {
            if (Math.Abs(actual - requested) > 0.001)
                throw new ArgumentException(dimension + " mismatch: loaded type measures " +
                    actual.ToString("0.###", Invariant) + " m; requested " +
                    requested.ToString("0.###", Invariant) + " m. Select a matching type.");
        }
        static void MatchSymbol(FamilySymbol symbol, Dictionary<string, object> args, bool door)
        {
            double? width = ParameterLength(symbol, door ? BuiltInParameter.DOOR_WIDTH : BuiltInParameter.WINDOW_WIDTH,
                BuiltInParameter.FAMILY_WIDTH_PARAM);
            double? height = ParameterLength(symbol, door ? BuiltInParameter.DOOR_HEIGHT : BuiltInParameter.WINDOW_HEIGHT,
                BuiltInParameter.FAMILY_HEIGHT_PARAM);
            if (!width.HasValue || !height.HasValue)
                throw new ArgumentException("This family type has no numeric width and height parameters. Select a dimensioned type.");
            Match(width.Value, N(args, "width_m", 0.01, 100), "Width");
            Match(height.Value, N(args, "height_m", 0.01, 100), "Height");
        }
        static void MatchBounds(Element element, Dictionary<string, object> args)
        {
            var box = element.get_BoundingBox(null);
            if (box == null) throw new ArgumentException("The placed family has no measurable bounding box.");
            var points = (from x in new[] { box.Min.X, box.Max.X }
                from y in new[] { box.Min.Y, box.Max.Y }
                from z in new[] { box.Min.Z, box.Max.Z }
                select box.Transform.OfPoint(new XYZ(x, y, z))).ToArray();
            Match(Metres(points.Max(p => p.X) - points.Min(p => p.X)), N(args, "width_m", 0.01, 100), "X extent");
            Match(Metres(points.Max(p => p.Y) - points.Min(p => p.Y)), N(args, "depth_m", 0.01, 100), "Y extent");
            Match(Metres(points.Max(p => p.Z) - points.Min(p => p.Z)), N(args, "height_m", 0.01, 100), "Z extent");
        }
        static List<XYZ> Polygon(Dictionary<string, object> args, double z)
        {
            var input = args["profile_m"] as IList;
            if (input == null || input.Count < 3 || input.Count > 128)
                throw new ArgumentException("A footprint needs 3 to 128 XY vertices.");
            var points = input.Cast<object>().Select(p => XY(p, z)).ToList();
            double twiceArea = 0;
            for (int i = 0; i < points.Count; i++)
            {
                var a = points[i]; var b = points[(i + 1) % points.Count];
                if (a.DistanceTo(b) < M(0.05)) throw new ArgumentException("Footprint edges must be at least 50 mm long.");
                twiceArea += a.X * b.Y - b.X * a.Y;
            }
            if (Math.Abs(twiceArea) < 2 * M(0.01) * M(0.01))
                throw new ArgumentException("Footprint area is too small.");
            if (twiceArea < 0) points.Reverse();
            return points;
        }
        static CurveLoop Loop(List<XYZ> points)
        {
            var loop = new CurveLoop();
            for (int i = 0; i < points.Count; i++) loop.Append(Line.CreateBound(points[i], points[(i + 1) % points.Count]));
            return loop;
        }
        static void SetOffset(Element element, BuiltInParameter parameter, double value)
        {
            var p = element.get_Parameter(parameter);
            if (p == null || p.IsReadOnly) throw new ArgumentException("The selected type does not permit the requested level offset.");
            if (!p.Set(M(value)) || Math.Abs(p.AsDouble() - M(value)) > M(0.001))
                throw new ArgumentException("Revit could not apply the requested offset to this element.");
        }
        internal static object Draw(Document doc, Level level, string tool, Dictionary<string, object> args)
        {
            if (tool == "draw_door" || tool == "draw_window")
            {
                bool door = tool == "draw_door";
                var wall = ById<Wall>(doc, args, "wall_id");
                var symbol = ById<FamilySymbol>(doc, args, "type_id");
                if (!Category(symbol, door ? BuiltInCategory.OST_Doors : BuiltInCategory.OST_Windows))
                    throw new ArgumentException("The family type category does not match the requested opening.");
                if (wall.LevelId != level.Id || !(wall.Location is LocationCurve) ||
                    !(((LocationCurve)wall.Location).Curve is Line))
                    throw new ArgumentException("Select a straight host wall on the requested level.");
                MatchSymbol(symbol, args, door);
                double sill = door ? 0 : N(args, "sill_height_m", 0, 100);
                double requestedHeight = N(args, "height_m", 0.01, 100);
                var line = (Line)((LocationCurve)wall.Location).Curve;
                var center = XY(args["center_xy_m"], level.ProjectElevation);
                var projected = line.Project(center);
                double along = projected == null ? -1 :
                    (projected.XYZPoint - line.GetEndPoint(0)).DotProduct(line.Direction);
                if (projected == null || projected.XYZPoint.DistanceTo(center) > M(0.02) ||
                    along < 0 || along > line.Length ||
                    center.DistanceTo(line.GetEndPoint(0)) < M(N(args, "width_m", 0.01, 100) / 2 + 0.05) ||
                    center.DistanceTo(line.GetEndPoint(1)) < M(N(args, "width_m", 0.01, 100) / 2 + 0.05))
                    throw new ArgumentException("Opening centre must lie on the straight wall with 50 mm clearance past each edge.");
                var wallBox = wall.get_BoundingBox(null);
                if (wallBox != null && wallBox.Max.Z - level.ProjectElevation < M(sill + requestedHeight - 0.001))
                    throw new ArgumentException("The opening exceeds the host wall height.");
                if (!symbol.IsActive) symbol.Activate();
                var instance = doc.Create.NewFamilyInstance(new XYZ(projected.XYZPoint.X, projected.XYZPoint.Y,
                    level.ProjectElevation), symbol, wall, level, StructuralType.NonStructural);
                if (!door) SetOffset(instance, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, sill);
                doc.Regenerate();
                return new { element_id = Id(instance), host_wall_id = Id(wall), type_id = Id(symbol),
                    width_m = N(args, "width_m", 0.01, 100), height_m = requestedHeight };
            }
            if (tool == "draw_component" || tool == "draw_column")
            {
                bool column = tool == "draw_column";
                var symbol = ById<FamilySymbol>(doc, args, "type_id");
                if (column ? !Category(symbol, BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns)
                    : !Category(symbol, BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_Furniture,
                        BuiltInCategory.OST_FurnitureSystems, BuiltInCategory.OST_Casework, BuiltInCategory.OST_SpecialityEquipment))
                    throw new ArgumentException("The family type category does not match this drawing tool.");
                if (!symbol.IsActive) symbol.Activate();
                var location = XY(args[column ? "center_xy_m" : "origin_xy_m"], level.ProjectElevation);
                var instance = doc.Create.NewFamilyInstance(location, symbol, level,
                    column && Category(symbol, BuiltInCategory.OST_StructuralColumns)
                        ? StructuralType.Column : StructuralType.NonStructural);
                doc.Regenerate();
                MatchBounds(instance, args);
                return new { element_id = Id(instance), type_id = Id(symbol), width_m = N(args, "width_m", 0.01, 100),
                    depth_m = N(args, "depth_m", 0.01, 100), height_m = N(args, "height_m", 0.01, 100) };
            }
            double offset = N(args, "offset_m", -100, 100);
            double thickness = N(args, "thickness_mm", 1, 2000);
            var points = Polygon(args, level.ProjectElevation);
            var typeId = ById<ElementType>(doc, args, "type_id");
            var hostType = typeId as HostObjAttributes;
            if (hostType == null || (tool == "draw_floor" && !(typeId is FloorType)) ||
                (tool == "draw_ceiling" && !(typeId is CeilingType)) ||
                (tool == "draw_roof" && !(typeId is RoofType)))
                throw new ArgumentException("Select a matching floor, ceiling or roof type from get_draw_catalog.");
            double actual = ThicknessMm(hostType);
            if (Math.Abs(actual - thickness) > 1.0)
                throw new ArgumentException("Loaded type thickness is " + actual.ToString("0.##", Invariant) +
                    " mm; requested " + thickness.ToString("0.##", Invariant) + " mm. Choose a matching type.");
            Element created;
            if (tool == "draw_floor")
            {
                var floor = Floor.Create(doc, new List<CurveLoop> { Loop(points) }, typeId.Id, level.Id);
                SetOffset(floor, BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM, offset);
                created = floor;
            }
            else if (tool == "draw_ceiling")
            {
                var ceiling = Ceiling.Create(doc, new List<CurveLoop> { Loop(points) }, typeId.Id, level.Id);
                SetOffset(ceiling, BuiltInParameter.CEILING_HEIGHTABOVELEVEL_PARAM, offset);
                created = ceiling;
            }
            else if (tool == "draw_roof")
            {
                var curves = new CurveArray();
                for (int i = 0; i < points.Count; i++) curves.Append(Line.CreateBound(points[i], points[(i + 1) % points.Count]));
                ModelCurveArray mapping;
                var roof = doc.Create.NewFootPrintRoof(curves, level, (RoofType)typeId, out mapping);
                foreach (ModelCurve edge in mapping) roof.set_DefinesSlope(edge, false);
                SetOffset(roof, BuiltInParameter.ROOF_LEVEL_OFFSET_PARAM, offset);
                created = roof;
            }
            else throw new ArgumentException("Unknown drawing tool: " + tool);
            return new { element_id = Id(created), type_id = Id(typeId), thickness_mm = actual,
                area_m2 = Math.Abs(points.Select((p, i) => p.X * points[(i + 1) % points.Count].Y -
                    points[(i + 1) % points.Count].X * p.Y).Sum()) / 2 / M(1) / M(1) };
        }
        internal static object Catalog(Document doc)
        {
            var families = new FilteredElementCollector(doc).OfClass(typeof(FamilySymbol))
                .Cast<FamilySymbol>().Where(s => Category(s, BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows,
                    BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_Furniture, BuiltInCategory.OST_FurnitureSystems,
                    BuiltInCategory.OST_Casework, BuiltInCategory.OST_SpecialityEquipment,
                    BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns))
                .OrderBy(s => s.Category.Name).ThenBy(s => s.FamilyName).ThenBy(s => s.Name)
                .Select(s => new { id = Id(s), category = s.Category.Name, family = s.FamilyName, type = s.Name,
                    width_m = ParameterLength(s, BuiltInParameter.DOOR_WIDTH, BuiltInParameter.WINDOW_WIDTH, BuiltInParameter.FAMILY_WIDTH_PARAM),
                    height_m = ParameterLength(s, BuiltInParameter.DOOR_HEIGHT, BuiltInParameter.WINDOW_HEIGHT, BuiltInParameter.FAMILY_HEIGHT_PARAM) }).ToArray();
            var hosts = new HostObjAttributes[][] {
                new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>().ToArray(),
                new FilteredElementCollector(doc).OfClass(typeof(CeilingType)).Cast<CeilingType>().ToArray(),
                new FilteredElementCollector(doc).OfClass(typeof(RoofType)).Cast<RoofType>().ToArray()
            }.SelectMany(types => types)
                .OrderBy(t => t.GetType().Name).ThenBy(t => t.Name)
                .Select(t => new { id = Id(t), category = t is FloorType ? "floor" : t is CeilingType ? "ceiling" : "roof",
                    type = t.Name, thickness_mm = t.GetCompoundStructure() == null ? (double?)null :
                        UnitUtils.ConvertFromInternalUnits(t.GetCompoundStructure().GetWidth(), UnitTypeId.Millimeters) }).ToArray();
            return new { family_types = families, host_types = hosts };
        }
    }
}
