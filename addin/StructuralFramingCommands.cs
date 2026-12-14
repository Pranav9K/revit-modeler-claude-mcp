using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace RevitModeler
{
    internal sealed partial class ModelCommands
    {
        static bool IsFramingType(FamilySymbol symbol)
        {
            return symbol != null && symbol.Category != null &&
                symbol.Category.Id == new ElementId(BuiltInCategory.OST_StructuralFraming) &&
                symbol.Family.FamilyPlacementType == FamilyPlacementType.CurveDrivenStructural;
        }

        static object FramingTypes(Document doc)
        {
            return new FilteredElementCollector(doc).OfCategory(BuiltInCategory.OST_StructuralFraming)
                .OfClass(typeof(FamilySymbol)).Cast<FamilySymbol>().Where(IsFramingType)
                .OrderBy(s => s.FamilyName).ThenBy(s => s.Name).ThenBy(s => s.Id.Value)
                .Select(s => new { id = Id(s), family = s.FamilyName, type = s.Name,
                    material = s.StructuralMaterialType.ToString(),
                    width_m = DrawCommands.ParameterLength(s, BuiltInParameter.STRUCTURAL_SECTION_COMMON_WIDTH),
                    height_m = DrawCommands.ParameterLength(s, BuiltInParameter.STRUCTURAL_SECTION_COMMON_HEIGHT)
                }).ToArray();
        }

        static bool MatchesFramingAxis(Curve curve, XYZ start, XYZ end)
        {
            if (!(curve is Line) || !curve.IsBound) return false;
            var a = curve.GetEndPoint(0);
            var b = curve.GetEndPoint(1);
            double tolerance = Metres(0.0001);
            return (a.DistanceTo(start) <= tolerance && b.DistanceTo(end) <= tolerance) ||
                (a.DistanceTo(end) <= tolerance && b.DistanceTo(start) <= tolerance);
        }

        static object PlaceFraming(Document doc, Level level, string tool, Dictionary<string, object> args)
        {
            var type = GetById(doc, Str(args, "type_id")) as FamilySymbol;
            if (!IsFramingType(type))
                throw new ArgumentException("Choose a loaded type from get_structural_framing_types.");
            XYZ start = ModelPoint(args["start_m"]), end = ModelPoint(args["end_m"]);
            if (start.DistanceTo(end) <= doc.Application.ShortCurveTolerance)
                throw new ArgumentException("Member length must exceed Revit's minimum curve length.");
            var requested = Line.CreateBound(start, end);
            var role = tool == "create_structural_beam" ? StructuralType.Beam : StructuralType.Brace;
            if (!type.IsActive) type.Activate();
            var member = doc.Create.NewFamilyInstance(requested, type, level, role);
            if (member == null || member.StructuralType != role || member.GetTypeId() != type.Id)
                throw new InvalidOperationException("Revit could not place the selected family with the requested framing role.");
            doc.Regenerate();
            var location = member.Location as LocationCurve;
            if (location == null) throw new InvalidOperationException("The placed framing has no location curve.");
            if (!MatchesFramingAxis(location.Curve, start, end))
            {
                // Some families initially place the location line at their reference level.
                location.Curve = requested;
                doc.Regenerate();
            }

            var rotation = member.get_Parameter(BuiltInParameter.STRUCTURAL_BEND_DIR_ANGLE);
            if (args.ContainsKey("rotation_deg"))
            {
                double radians = Number(args["rotation_deg"], -360, 360) * Math.PI / 180;
                if (rotation == null || rotation.StorageType != StorageType.Double)
                    throw new ArgumentException("This family does not expose cross-section rotation.");
                if (Math.Abs(Math.IEEERemainder(rotation.AsDouble() - radians, 2 * Math.PI)) > 1e-7)
                {
                    if (rotation.IsReadOnly || !rotation.Set(radians))
                        throw new InvalidOperationException("Revit could not set the requested cross-section rotation.");
                    doc.Regenerate();
                    if (Math.Abs(Math.IEEERemainder(rotation.AsDouble() - radians, 2 * Math.PI)) > 1e-7)
                        throw new InvalidOperationException("Revit changed the requested cross-section rotation.");
                }
            }
            var axis = location.Curve;
            if (!MatchesFramingAxis(axis, start, end))
                throw new InvalidOperationException("The framing location line differs from the requested endpoints.");
            return new { element_id = Id(member), type_id = Id(type), level_id = Id(level), role = role.ToString(),
                start_m = LinkedRoomCommands.Coordinates(axis.GetEndPoint(0)), end_m = LinkedRoomCommands.Coordinates(axis.GetEndPoint(1)),
                length_m = LinkedRoomCommands.Metres(axis.Length), rotation_deg = rotation == null || rotation.StorageType != StorageType.Double
                    ? (double?)null : rotation.AsDouble() * 180 / Math.PI };
        }
    }
}
