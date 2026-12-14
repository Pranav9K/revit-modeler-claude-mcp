using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal sealed partial class ModelCommands
    {
        static XYZ ModelPoint(object value)
        {
            var xyz = value as IList;
            if (xyz == null || xyz.Count != 3) throw new ArgumentException("Supply XYZ in model metres.");
            return new XYZ(Metres(Number(xyz[0], -10000, 10000)), Metres(Number(xyz[1], -10000, 10000)),
                Metres(Number(xyz[2], -10000, 10000)));
        }

        static CurveLoop ClosePolygon(IList<XYZ> points, double minEdge)
        {
            var loop = new CurveLoop();
            for (int i = 0; i < points.Count; i++)
            {
                XYZ a = points[i], b = points[(i + 1) % points.Count];
                if (a.DistanceTo(b) <= minEdge)
                    throw new ArgumentException("A profile edge is shorter than Revit's minimum curve length.");
                loop.Append(Line.CreateBound(a, b));
            }
            return loop;
        }

        static object CreateAxialSolid(Document doc, string tool, Dictionary<string, object> args)
        {
            XYZ start = ModelPoint(args["start_m"]), end = ModelPoint(args["end_m"]);
            double length = start.DistanceTo(end);
            double minEdge = doc.Application.ShortCurveTolerance;
            if (length <= minEdge) throw new ArgumentException("The axis must exceed Revit's minimum curve length.");
            XYZ axis = (end - start).Normalize();
            // Local U is horizontal. At a vertical axis choose model X; V completes the frame.
            XYZ horizontal = XYZ.BasisZ.CrossProduct(axis);
            XYZ u = horizontal.GetLength() > 1e-9 ? horizontal.Normalize()
                : (XYZ.BasisX - axis * axis.X).Normalize();
            XYZ v = axis.CrossProduct(u).Normalize();
            Solid solid;
            if (tool == "create_round_solid")
            {
                double r0 = Metres(Number(args["start_radius_m"], 0, 10000));
                double r1 = Metres(Number(args["end_radius_m"], 0, 10000));
                if (r0 == 0 && r1 == 0) throw new ArgumentException("At least one radius must be positive.");
                var outline = new List<XYZ> { start };
                if (r0 > 0) outline.Add(start + u * r0);
                if (r1 > 0) outline.Add(end + u * r1);
                outline.Add(end);
                var frame = new Frame(start, u, v, axis);
                solid = GeometryCreationUtilities.CreateRevolvedGeometry(frame,
                    new[] { ClosePolygon(outline, minEdge) }, 0, 2 * Math.PI);
            }
            else
            {
                var profile = args["profile_m"] as IList;
                if (profile == null || profile.Count < 3 || profile.Count > 128)
                    throw new ArgumentException("Use 3 to 128 cross-section vertices.");
                double roll = args.ContainsKey("roll_deg") ? Number(args["roll_deg"], -360, 360) * Math.PI / 180 : 0;
                XYZ rolledU = u * Math.Cos(roll) + v * Math.Sin(roll);
                XYZ rolledV = axis.CrossProduct(rolledU);
                var points = profile.Cast<object>().Select(pair => {
                    var p = Point(pair, 0);
                    return start + rolledU * p.X + rolledV * p.Y;
                }).ToArray();
                solid = GeometryCreationUtilities.CreateExtrusionGeometry(
                    new[] { ClosePolygon(points, minEdge) }, axis, length);
            }
            return NewSolid(doc, args, solid, "axial:");
        }
    }
}
