using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitModeler
{
    internal sealed class NoLabelSpace : InvalidOperationException
    {
        internal NoLabelSpace() : base("No clear label position was found within 32 printed mm. Use a smaller size, a nearby anchor, or exact placement.") { }
        internal NoLabelSpace(string message) : base(message) { }
    }

    internal sealed class AnnotationLayout
    {
        readonly Document doc;
        readonly ViewPlan view;
        readonly XYZ right, up;
        readonly double paperMm;
        readonly List<double[][]> crop = new List<double[][]>();
        readonly Dictionary<ElementId, LabelBox> occupied = new Dictionary<ElementId, LabelBox>();
        readonly List<LabelStroke> strokes = new List<LabelStroke>();
        readonly HashSet<ElementId> annotations = new HashSet<ElementId>();
        readonly List<RevitLinkInstance> links = new List<RevitLinkInstance>();
        readonly List<BuiltInCategory> modelCategories = new List<BuiltInCategory> {
            BuiltInCategory.OST_Walls, BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows,
            BuiltInCategory.OST_Columns, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming,
            BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_Conduit,
            BuiltInCategory.OST_ConduitFitting, BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctFitting,
            BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeFitting, BuiltInCategory.OST_LightingFixtures,
            BuiltInCategory.OST_ElectricalEquipment, BuiltInCategory.OST_ElectricalFixtures, BuiltInCategory.OST_TelephoneDevices,
            BuiltInCategory.OST_GenericModel, BuiltInCategory.OST_MechanicalEquipment, BuiltInCategory.OST_PlumbingFixtures,
            BuiltInCategory.OST_FabricationHangers,
            BuiltInCategory.OST_Furniture, BuiltInCategory.OST_DetailComponents, BuiltInCategory.OST_Lines
        };

        internal AnnotationLayout(Document doc, ViewPlan view)
        {
            this.doc = doc;
            this.view = view;
            right = view.RightDirection.Normalize();
            up = view.UpDirection.Normalize();
            paperMm = UnitUtils.ConvertToInternalUnits(view.Scale, UnitTypeId.Millimeters);
            if (view.CropBoxActive)
            {
                using (var manager = view.GetCropRegionShapeManager())
                {
                    if (manager.Split)
                        throw new InvalidOperationException("Automatic placement requires an unsplit floor plan. Use exact placement in a split view.");
                    foreach (var loop in manager.GetCropShape())
                        crop.Add(loop.Select(c => c.GetEndPoint(0)).Select(p => new[] { p.DotProduct(right), p.DotProduct(up) }).ToArray());
                }
            }
            var categories = new HashSet<ElementId>(modelCategories.Select(c => new ElementId(c)));
            foreach (Category category in doc.Settings.Categories)
                if (category.CategoryType == CategoryType.Annotation)
                    categories.Add(category.Id);
            categories.Add(new ElementId(BuiltInCategory.OST_RvtLinks));
            foreach (var element in new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType()
                .WherePasses(new ElementMulticategoryFilter(categories.ToList())))
            {
                var link = element as RevitLinkInstance;
                if (link != null) { if (link.GetLinkDocument() != null) links.Add(link); continue; }
                // View markers and the crop element may cover the whole drawing.
                if (element is View || element.Category == null ||
                    element.Category.Id.Value == (long)BuiltInCategory.OST_Views) continue;
                Remember(element);
            }
        }

        LabelBox? Bounds(BoundingBoxXYZ box, Transform transform)
        {
            if (box == null) return null;
            var points = from x in new[] { box.Min.X, box.Max.X }
                from y in new[] { box.Min.Y, box.Max.Y }
                from z in new[] { box.Min.Z, box.Max.Z }
                select transform.OfPoint(box.Transform.OfPoint(new XYZ(x, y, z)));
            var vertices = points.ToArray();
            return new LabelBox(vertices.Min(p => p.DotProduct(right)), vertices.Min(p => p.DotProduct(up)),
                vertices.Max(p => p.DotProduct(right)), vertices.Max(p => p.DotProduct(up)));
        }

        internal void Remember(Element element)
        {
            if (AddStroke(element, Transform.Identity, strokes)) return;
            var box = Bounds(element.get_BoundingBox(view), Transform.Identity);
            if (box.HasValue) occupied[element.Id] = box.Value;
            if (element.Category != null && element.Category.CategoryType == CategoryType.Annotation)
                annotations.Add(element.Id);
        }

        bool AddStroke(Element element, Transform transform, List<LabelStroke> result)
        {
            // A diagonal tray's axis-aligned box can cover several rooms of
            // empty space. Use the actual run and its width for straight trays.
            var tray = element as Autodesk.Revit.DB.Electrical.CableTray;
            if (tray == null) return false;
            var location = tray.Location as LocationCurve;
            var line = location == null ? null : location.Curve as Line;
            if (line == null || !line.IsBound) return false;
            var a = transform.OfPoint(line.GetEndPoint(0));
            var b = transform.OfPoint(line.GetEndPoint(1));
            if (Math.Abs(a.Z - b.Z) > 1e-6) return false;
            // The cross-section diagonal also covers rotated trays.
            double radius = Math.Sqrt(tray.Width * tray.Width + tray.Height * tray.Height) / 2;
            result.Add(new LabelStroke(a.DotProduct(right), a.DotProduct(up), b.DotProduct(right), b.DotProduct(up), radius));
            return true;
        }

        List<LabelBox> Obstacles(ElementId exclude, LabelBox area, List<LabelStroke> nearbyStrokes)
        {
            var obstacles = occupied.Where(p => p.Key != exclude && area.Overlaps(p.Value)).Select(p => p.Value).ToList();
            // Query only nearby geometry of loaded, visible link instances, in
            // link coordinates. Never enumerate an entire linked document.
            foreach (var link in links)
            {
                var transform = link.GetTotalTransform();
                var extent = Bounds(link.get_BoundingBox(view), Transform.Identity);
                if (extent.HasValue && !area.Overlaps(extent.Value)) continue;
                var inverse = transform.Inverse;
                var vertices = (from x in new[] { area.Left, area.Right } from y in new[] { area.Bottom, area.Top }
                    from z in new[] { -40000.0, 40000.0 }
                    select inverse.OfPoint(right * x + up * y + XYZ.BasisZ * z)).ToArray();
                using (var outline = new Outline(new XYZ(vertices.Min(p => p.X), vertices.Min(p => p.Y), vertices.Min(p => p.Z)),
                    new XYZ(vertices.Max(p => p.X), vertices.Max(p => p.Y), vertices.Max(p => p.Z))))
                using (var elements = new FilteredElementCollector(doc, view.Id, link.Id))
                {
                    foreach (var element in elements.WhereElementIsNotElementType()
                        .WherePasses(new ElementMulticategoryFilter(modelCategories)).WherePasses(new BoundingBoxIntersectsFilter(outline)))
                    {
                        var box = Bounds(element.get_BoundingBox(null), transform);
                        if (box.HasValue && area.Overlaps(box.Value) && !AddStroke(element, transform, nearbyStrokes))
                            obstacles.Add(box.Value);
                    }
                }
            }
            return obstacles;
        }

        internal static XYZ Position(Element e)
        {
            if (e is IndependentTag) return ((IndependentTag)e).TagHeadPosition;
            if (e is RoomTag) return ((RoomTag)e).TagHeadPosition;
            if (e is TextNote) return ((TextNote)e).Coord;
            if (e is FamilyInstance && e.Category != null && e.Category.Id.Value == (long)BuiltInCategory.OST_GenericAnnotation &&
                e.Location is LocationPoint) return ((LocationPoint)e.Location).Point;
            throw new ArgumentException("Choose a text note, element tag, room tag or point-based Generic Annotation in the target floor plan.");
        }

        void Move(Element e, XYZ point)
        {
            if (Position(e).DistanceTo(point) < 1e-8) return;
            if (e is IndependentTag) ((IndependentTag)e).TagHeadPosition = point;
            else if (e is RoomTag) ((RoomTag)e).TagHeadPosition = point;
            else if (e is TextNote) ((TextNote)e).Coord = point;
            else ElementTransformUtils.MoveElement(doc, e.Id, point - Position(e));
            doc.Regenerate();
        }

        LabelBox HeadBounds(Element e)
        {
            LabelBox? bounds;
            var tag = e as IndependentTag;
            // A leader's fixed endpoint is on its host. Only the head is
            // translated by TagHeadPosition. Rollback preserves all leader settings.
            if (tag != null && tag.HasLeader)
            {
                using (var probe = new SubTransaction(doc))
                {
                    probe.Start();
                    tag.HasLeader = false;
                    doc.Regenerate();
                    bounds = Bounds(tag.get_BoundingBox(view), Transform.Identity);
                    probe.RollBack();
                }
            }
            else bounds = Bounds(e.get_BoundingBox(view), Transform.Identity);
            if (!bounds.HasValue) throw new InvalidOperationException("Revit could not measure this annotation in the target view.");
            return bounds.Value;
        }

        internal static Func<XYZ, bool> InsideRoom(Room room, RevitLinkInstance link)
        {
            var inverse = link == null ? Transform.Identity : link.GetTotalTransform().Inverse;
            var box = room.get_BoundingBox(null);
            if (box == null) throw new InvalidOperationException("Cannot determine the room's vertical extent.");
            double z = (box.Min.Z + box.Max.Z) / 2;
            return p => { var local = inverse.OfPoint(p); return room.IsPointInRoom(new XYZ(local.X, local.Y, z)); };
        }

        internal LabelBox SupportBounds(Element support, RevitLinkInstance link)
        {
            var box = link == null ? support.get_BoundingBox(view) : support.get_BoundingBox(null);
            var bounds = Bounds(box, link == null ? Transform.Identity : link.GetTotalTransform());
            if (!bounds.HasValue) throw new ArgumentException("Cannot measure the support in this floor plan.");
            return bounds.Value;
        }

        internal double[] CalloutShift(LabelBox frame, XYZ end)
        {
            var area = frame.Expand(33 * paperMm);
            var nearbyStrokes = strokes.Where(s => area.Overlaps(s.Bounds)).ToList();
            var obstacles = Obstacles(ElementId.InvalidElementId, area, nearbyStrokes);
            double endX = end.DotProduct(right);
            var candidates = LabelSearch.Candidates(frame, 2 * paperMm, paperMm, obstacles, (box, dx, dy) =>
                (endX >= box.Right + paperMm || endX <= box.Left - paperMm) &&
                (crop.Count == 0 || crop.Any(box.Inside)) &&
                !nearbyStrokes.Any(s => s.Intersects(box.Expand(paperMm))));
            var shift = candidates.FirstOrDefault();
            if (shift == null) throw new NoLabelSpace("No clear position for the complete tray callout within 32 printed mm.");
            return shift;
        }

        internal void Place(Element element, Func<XYZ, bool> inRoom, XYZ target, LabelBox? support)
        {
            var start = Position(element);
            var currentBody = HeadBounds(element);
            if (support.HasValue)
            {
                PlaceSupport(element, currentBody, support.Value, target ?? start);
                return;
            }
            var preferred = target ?? start;
            var delta = preferred - start;
            var body = currentBody.Shift(delta.DotProduct(right), delta.DotProduct(up));
            var area = body.Expand(33 * paperMm);
            var nearbyStrokes = strokes.Where(s => area.Overlaps(s.Bounds)).ToList();
            var obstacles = Obstacles(element.Id, area, nearbyStrokes);
            var tag = element as IndependentTag;
            var withLeader = tag != null && tag.HasLeader;
            var leaderNeighbors = withLeader
                ? occupied.Where(p => p.Key != element.Id && annotations.Contains(p.Key)).Select(p => p.Value).ToArray()
                : new LabelBox[0];
            Func<LabelBox, double, double, bool> allowed = (box, dx, dy) =>
            {
                if (crop.Count > 0 && !crop.Any(box.Inside)) return false;
                var padded = box.Expand(paperMm);
                if (nearbyStrokes.Any(s => s.Intersects(padded))) return false;
                if (inRoom == null) return true;
                if (!inRoom(preferred + right * dx + up * dy)) return false;
                foreach (var x in new[] { box.Left, box.Right })
                    foreach (var y in new[] { box.Bottom, box.Top })
                        if (!inRoom(right * x + up * y + XYZ.BasisZ * start.Z)) return false;
                return true;
            };
            // Regenerating every rejected guess can stall Revit on a crowded plan.
            // Rank in memory first and verify at most twelve actual placements per size.
            var candidates = LabelSearch.Candidates(body, 2 * paperMm, paperMm, obstacles, allowed);
            if (target != null && delta.GetLength() <= 32 * paperMm)
            {
                var padded = currentBody.Expand(paperMm);
                var stay = new[] { -delta.DotProduct(right), -delta.DotProduct(up) };
                if (!obstacles.Any(padded.Overlaps) && allowed(currentBody, stay[0], stay[1]))
                    candidates = new[] { stay }.Concat(candidates);
            }
            foreach (var shift in candidates.Take(12))
            {
                Move(element, preferred + right * shift[0] + up * shift[1]);
                var actual = HeadBounds(element);
                var padded = actual.Expand(paperMm);
                if (!area.Expand(1e-7).Contains(padded) || obstacles.Any(padded.Overlaps) || !allowed(actual, shift[0], shift[1])) continue;
                if (withLeader)
                {
                    var route = Bounds(element.get_BoundingBox(view), Transform.Identity);
                    if (!route.HasValue || leaderNeighbors.Any(route.Value.Overlaps)) continue;
                }
                return;
            }
            throw new NoLabelSpace();
        }

        void PlaceSupport(Element element, LabelBox body, LabelBox support, XYZ anchor)
        {
            double x = anchor.DotProduct(right), y = anchor.DotProduct(up);
            // A support can span a tray. Its left bounding-box edge may be on
            // the opposite side from its insertion point, so test both sides.
            var shifts = new[] { body.ShiftBesideSupport(support, paperMm),
                body.ShiftRightOfSupport(support, paperMm) }
                .OrderBy(s => body.Shift(s[0], s[1]).DistanceTo(x, y));
            var start = Position(element);
            foreach (var shift in shifts)
            {
                var candidate = body.Shift(shift[0], shift[1]);
                // Three printed millimetres is the maximum gap between the
                // actual support insertion point and the label body.
                if (candidate.DistanceTo(x, y) > 3 * paperMm) continue;
                var padded = candidate.Expand(paperMm);
                if (crop.Count > 0 && !crop.Any(candidate.Inside)) continue;
                var nearbyStrokes = strokes.Where(s => padded.Overlaps(s.Bounds)).ToList();
                if (nearbyStrokes.Any(s => s.Intersects(padded)) ||
                    Obstacles(element.Id, padded, nearbyStrokes).Any(padded.Overlaps)) continue;
                Move(element, start + right * shift[0] + up * shift[1]);
                var actual = HeadBounds(element);
                var actualPadded = actual.Expand(paperMm);
                nearbyStrokes = strokes.Where(s => actualPadded.Overlaps(s.Bounds)).ToList();
                if (actual.DistanceTo(x, y) <= 3 * paperMm &&
                    (crop.Count == 0 || crop.Any(actual.Inside)) &&
                    !nearbyStrokes.Any(s => s.Intersects(actualPadded)) &&
                    !Obstacles(element.Id, actualPadded, nearbyStrokes).Any(actualPadded.Overlaps)) return;
            }
            throw new NoLabelSpace("No clear tag position was found on either side within 3 printed mm of the support insertion point.");
        }
    }
}
