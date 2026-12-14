using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static partial class NativeCommands
    {
        static IEnumerable<Grid> Grids(Document doc)
        {
            return new FilteredElementCollector(doc).OfClass(typeof(Grid)).Cast<Grid>().OrderBy(g => g.Id.Value);
        }

        static object GridGeometry(Grid grid)
        {
            var curve = grid.Curve;
            return new { id = grid.Id.Value, name = grid.Name, kind = grid.IsCurved ? "arc" : "line",
                start_xyz_m = LinkedRoomCommands.Coordinates(curve.GetEndPoint(0)),
                mid_xyz_m = LinkedRoomCommands.Coordinates(curve.Evaluate(0.5, true)),
                end_xyz_m = LinkedRoomCommands.Coordinates(curve.GetEndPoint(1)) };
        }

        sealed class PlanGrid
        {
            internal readonly Grid Grid;
            internal readonly ElementId Chain;
            internal readonly Curve Curve;
            readonly XYZ normal;

            internal PlanGrid(Grid grid)
            {
                Grid = grid;
                Chain = MultiSegmentGrid.GetMultiSegementGridId(grid);
                var curve = grid.Curve;
                Curve = curve.CreateTransformed(Transform.CreateTranslation(new XYZ(0, 0, -curve.GetEndPoint(0).Z)));
                var line = Curve as Line;
                if (line != null)
                {
                    var n = new XYZ(-line.Direction.Y, line.Direction.X, 0);
                    double dominant = Math.Abs(n.X) >= Math.Abs(n.Y) ? n.X : n.Y;
                    normal = dominant < 0 ? -n : n;
                }
            }

            internal object Offset(XYZ point)
            {
                double feet;
                if (normal != null) feet = (point - Curve.GetEndPoint(0)).DotProduct(normal);
                else
                {
                    var arc = (Arc)Curve;
                    feet = point.DistanceTo(arc.Center) - arc.Radius;
                }
                return new { id = Grid.Id.Value, name = Grid.Name, offset_m = LinkedRoomCommands.Metres(feet) };
            }
        }

        sealed class GridCrossing
        {
            internal XYZ Point;
            internal PlanGrid First, Second;
        }

        static List<GridCrossing> GridCrossings(Document doc)
        {
            var grids = Grids(doc).Select(g => new PlanGrid(g)).ToArray();
            var crossings = new List<GridCrossing>();
            for (int i = 0; i < grids.Length; i++)
            {
                var a = grids[i];
                for (int j = i + 1; j < grids.Length; j++)
                {
                    var b = grids[j];
                    if (a.Chain != ElementId.InvalidElementId && a.Chain == b.Chain) continue;
                    IntersectionResultArray hits;
                    if (a.Curve.Intersect(b.Curve, out hits) != SetComparisonResult.Overlap || hits == null) continue;
                    foreach (IntersectionResult hit in hits)
                    {
                        var p = hit.XYZPoint;
                        if (p != null) crossings.Add(new GridCrossing { Point = p, First = a, Second = b });
                    }
                }
            }
            return crossings;
        }

        static object GridLocations(Document doc, IDictionary<string, object> args)
        {
            var crossings = GridCrossings(doc);
            var rows = new List<object>();
            foreach (var id in Items(args["element_ids"]).Select(EId))
            {
                var element = doc.GetElement(id);
                var position = element == null ? null : ModelLocation(element);
                if (position == null || crossings.Count == 0)
                {
                    string reason = element == null ? "element_not_found" : position == null ? "no_location" : "no_grid_intersection";
                    rows.Add(new { id = id.Value, xyz_m = CoordinatesOrNull(position), error = reason });
                    continue;
                }
                var xy = new XYZ(position.X, position.Y, 0);
                GridCrossing nearest = null;
                double distance = double.PositiveInfinity;
                foreach (var crossing in crossings)
                {
                    double d = crossing.Point.DistanceTo(xy);
                    if (d < distance) { nearest = crossing; distance = d; }
                }
                rows.Add(new { id = id.Value, xyz_m = LinkedRoomCommands.Coordinates(position),
                    intersection_xy_m = new[] { LinkedRoomCommands.Metres(nearest.Point.X), LinkedRoomCommands.Metres(nearest.Point.Y) },
                    distance_m = LinkedRoomCommands.Metres(distance), grids = new[] { nearest.First.Offset(xy), nearest.Second.Offset(xy) } });
            }
            return rows;
        }
    }
}
