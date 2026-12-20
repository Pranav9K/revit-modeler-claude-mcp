using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitModeler
{
    internal static class AnnotationTagCommands
    {
        internal static bool UseSupportLayout(Element target, Dictionary<string, object> args)
        {
            if (args.ContainsKey("support_layout")) return (bool)args["support_layout"];
            if (target.Category != null && target.Category.Id.Value == (long)BuiltInCategory.OST_FabricationHangers)
                return true;
            var instance = target as FamilyInstance;
            if (instance == null) return false;
            var names = instance.Symbol.FamilyName + " " + instance.Name;
            names = Regex.Replace(names, "(?<=[a-z])(?=[A-Z])", " ");
            return Regex.IsMatch(names, "(?<![a-z])(supports?|hangers?|unistrut)(?![a-z])",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        internal static object Create(Document host, ViewPlan view, Dictionary<string, object> args)
        {
            string mode = args.ContainsKey("mode") ? ModelCommands.Str(args, "mode") : "element_tag";
            double z = view.GenLevel == null ? 0 : view.GenLevel.ProjectElevation;
            FamilySymbol type = null;
            if (args.ContainsKey("tag_type_id"))
            {
                type = ModelCommands.GetById(host, ModelCommands.Str(args, "tag_type_id")) as FamilySymbol;
                if (type == null) throw new ArgumentException("tag_type_id must identify a loaded family type in the host model.");
            }

            if (mode == "annotation_symbol")
            {
                return PlaceSymbol(host, view, args, Anchor(host, view, args, "tag_xy_m", z), type);
            }
            if (mode == "element_tag") return PlaceElementTag(host, view, args, z, type);
            throw new ArgumentException("Choose element_tag or annotation_symbol.");
        }

        internal static XYZ Anchor(Document host, ViewPlan view, Dictionary<string, object> args, string xyKey, double z)
        {
            if (args.ContainsKey(xyKey)) return ModelCommands.Point(args[xyKey], z);
            RevitLinkInstance link;
            var target = AnchorElement(host, view, args, out link);
            return TargetPoint(target, view, link, z);
        }

        internal static Element AnchorElement(Document host, ViewPlan view, Dictionary<string, object> args, out RevitLinkInstance link)
        {
            link = args.ContainsKey("link_instance_id")
                ? LinkedRoomCommands.LinkFromId(host, ModelCommands.Str(args, "link_instance_id")) : null;
            var target = ModelCommands.GetById(link == null ? host : link.GetLinkDocument(), ModelCommands.Str(args, "anchor_element_id"));
            if (!VisibleTarget(host, view, target, link))
                throw new ArgumentException("Choose an anchor visible in the target floor plan.");
            return target;
        }

        internal static bool VisibleTarget(Document host, ViewPlan view, Element target, RevitLinkInstance link)
        {
            using (var candidates = link == null ? new FilteredElementCollector(host, view.Id)
                : new FilteredElementCollector(host, view.Id, link.Id))
            using (var ids = new ElementIdSetFilter(new HashSet<ElementId> { target.Id }))
                return candidates.WherePasses(ids).FirstElementId() != ElementId.InvalidElementId;
        }

        internal static XYZ TargetPoint(Element target, ViewPlan view, RevitLinkInstance link, double z)
        {
            Transform toHost = link == null ? Transform.Identity : link.GetTotalTransform();
            var curveLocation = target.Location as LocationCurve;
            if (curveLocation != null && curveLocation.Curve != null)
            {
                XYZ mid = toHost.OfPoint(curveLocation.Curve.Evaluate(0.5, true));
                return new XYZ(mid.X, mid.Y, z);
            }
            var pointLocation = target.Location as LocationPoint;
            if (pointLocation != null)
            {
                XYZ pt = toHost.OfPoint(pointLocation.Point);
                return new XYZ(pt.X, pt.Y, z);
            }
            var box = target.get_BoundingBox(null) ?? (link == null ? target.get_BoundingBox(view) : null);
            if (box != null)
            {
                XYZ center = toHost.OfPoint(box.Transform.OfPoint((box.Min + box.Max) * 0.5));
                return new XYZ(center.X, center.Y, z);
            }
            throw new ArgumentException("Could not determine the target element's XY location. Supply a position in host XY metres.");
        }

        static object PlaceElementTag(Document host, ViewPlan view, Dictionary<string, object> args,
            double z, FamilySymbol type)
        {
            if (args.ContainsKey("text_parameter_name") || args.ContainsKey("text"))
                throw new ArgumentException("An element tag displays labels from the tagged element. Use annotation_symbol for custom text.");

            var link = args.ContainsKey("link_instance_id")
                ? LinkedRoomCommands.LinkFromId(host, ModelCommands.Str(args, "link_instance_id")) : null;
            var source = link == null ? host : link.GetLinkDocument();
            var target = ModelCommands.GetById(source, ModelCommands.Str(args, "element_id"));
            if (target is Room)
                throw new ArgumentException("Use create_room_tag for Rooms. Supply link_instance_id for a linked Room.");
            if (target is TextNote || target is Dimension || target is IndependentTag || target is SpatialElementTag)
                throw new ArgumentException("This annotation cannot be tagged directly. Place a separate annotation_symbol beside it.");
            if (link != null && link.IsHidden(view))
                throw new InvalidOperationException("The selected link is hidden in the target floor plan.");
            if (link == null && ((target.ViewSpecific && target.OwnerViewId != view.Id) || target.IsHidden(view)))
                throw new InvalidOperationException("The target element is hidden or belongs to a different view.");
            if (type != null && (type.Category == null || !type.Category.IsTagCategory))
                throw new ArgumentException("Choose a loaded tag family type compatible with the target element.");

            XYZ tagPoint = args.ContainsKey("tag_xy_m")
                ? ModelCommands.Point(args["tag_xy_m"], z)
                : TargetPoint(target, view, link, z);
            var reference = new Reference(target);
            if (link != null) reference = reference.CreateLinkReference(link);
            bool auto = AnnotationEdits.Automatic(args, !args.ContainsKey("tag_xy_m"));
            if (auto && !VisibleTarget(host, view, target, link))
                throw new ArgumentException("The tagged element is outside the target view's visible elements.");
            bool supportLayout = auto && !args.ContainsKey("tag_xy_m") && !args.ContainsKey("leader_anchor_xy_m")
                && UseSupportLayout(target, args);
            bool hasLeader = args.ContainsKey("leader_anchor_xy_m") || (auto && !supportLayout);
            var insertion = args.ContainsKey("leader_anchor_xy_m") ? ModelCommands.Point(args["leader_anchor_xy_m"], tagPoint.Z) : tagPoint;
            IndependentTag tag;
            try
            {
                tag = type == null
                    ? IndependentTag.Create(host, view.Id, reference, hasLeader, TagMode.TM_ADDBY_CATEGORY,
                        TagOrientation.Horizontal, insertion)
                    : IndependentTag.Create(host, type.Id, view.Id, reference, hasLeader,
                        TagOrientation.Horizontal, insertion);
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException e)
            {
                throw new InvalidOperationException("Revit rejected the tag. Check the target, view, and tag family compatibility. " + e.Message, e);
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException e)
            {
                throw new InvalidOperationException("Revit could not create the tag. Check that a compatible tag family is loaded. " + e.Message, e);
            }
            if (tag == null) throw new InvalidOperationException("Revit did not create a tag.");
            if (args.ContainsKey("leader_anchor_xy_m") && tag.CanLeaderEndConditionBeAssigned(LeaderEndCondition.Free))
            {
                tag.LeaderEndCondition = LeaderEndCondition.Free;
                tag.SetLeaderEnd(reference, insertion);
            }
            if (hasLeader) tag.TagHeadPosition = tagPoint;
            var scene = supportLayout ? new AnnotationLayout(host, view) : null;
            LabelBox? support = supportLayout ? scene.SupportBounds(target, link) : (LabelBox?)null;
            var layout = AnnotationEdits.Arrange(host, view, args, tag, auto, scene: scene,
                target: supportLayout ? TargetPoint(target, view, link, tagPoint.Z) : null, support: support);
            if (!auto && !tag.HasLeader && UseSupportLayout(target, args))
                CheckSupportTagDistance(tag, view, TargetPoint(target, view, link, tagPoint.Z));
            tagPoint = tag.TagHeadPosition;
            return new {
                tag_id = ModelCommands.Id(tag), view_id = ModelCommands.Id(view),
                tag_type_id = ModelCommands.Id(host.GetElement(tag.GetTypeId())),
                element_id = ModelCommands.Id(target),
                link_instance_id = link == null ? null : ModelCommands.Id(link),
                tag_xy_m = new[] { LinkedRoomCommands.Metres(tagPoint.X), LinkedRoomCommands.Metres(tagPoint.Y) },
                associated = true, layout
            };
        }

        static void CheckSupportTagDistance(IndependentTag tag, ViewPlan view, XYZ anchor)
        {
            var box = tag.get_BoundingBox(view);
            if (box == null) throw new InvalidOperationException("Revit could not measure the support tag in this view.");
            var right = view.RightDirection.Normalize();
            var up = view.UpDirection.Normalize();
            var points = (from x in new[] { box.Min.X, box.Max.X }
                from y in new[] { box.Min.Y, box.Max.Y }
                from z in new[] { box.Min.Z, box.Max.Z }
                select box.Transform.OfPoint(new XYZ(x, y, z))).ToArray();
            var body = new LabelBox(points.Min(p => p.DotProduct(right)), points.Min(p => p.DotProduct(up)),
                points.Max(p => p.DotProduct(right)), points.Max(p => p.DotProduct(up)));
            double limit = UnitUtils.ConvertToInternalUnits(3 * view.Scale, UnitTypeId.Millimeters);
            if (body.DistanceTo(anchor.DotProduct(right), anchor.DotProduct(up)) > limit)
                throw new ArgumentException("The exact support tag is more than 3 printed mm from its support. Omit tag_xy_m for automatic placement, or use a leader for a distant label.");
        }

        static object PlaceSymbol(Document host, ViewPlan view, Dictionary<string, object> args,
            XYZ tagPoint, FamilySymbol type)
        {
            if (args.ContainsKey("element_id") ||
                args.ContainsKey("leader_anchor_xy_m"))
                throw new ArgumentException("An annotation_symbol takes a position and type. It does not attach to another element or use a tag leader.");
            if (type == null || type.Category == null ||
                type.Category.Id.Value != (long)BuiltInCategory.OST_GenericAnnotation ||
                type.Family.FamilyPlacementType != FamilyPlacementType.ViewBased)
                throw new ArgumentException("Choose a loaded view-based Generic Annotation family type using tag_type_id.");

            bool setText = args.ContainsKey("text");
            if (setText != args.ContainsKey("text_parameter_name"))
                throw new ArgumentException("Supply both text and text_parameter_name to set a label.");
            if (!type.IsActive)
            {
                type.Activate();
                host.Regenerate();
            }
            var symbol = host.Create.NewFamilyInstance(tagPoint, type, view);
            if (symbol == null) throw new InvalidOperationException("Revit did not place the annotation symbol.");
            if (setText)
            {
                string name = ModelCommands.Str(args, "text_parameter_name");
                var parameters = symbol.GetParameters(name).Where(p =>
                    !p.IsReadOnly && p.StorageType == StorageType.String).ToArray();
                if (parameters.Length != 1)
                    throw new ArgumentException("The family must have one writable instance Text parameter with that exact name.");
                var text = args["text"] as string;
                if (text == null || text.Length > 500)
                    throw new ArgumentException("Annotation text must be a string of at most 500 characters.");
                if (parameters[0].AsString() != text && !parameters[0].Set(text))
                    throw new InvalidOperationException("Revit could not set the annotation label.");
            }
            var layout = AnnotationEdits.Arrange(host, view, args, symbol, !args.ContainsKey("tag_xy_m"));
            return new {
                annotation_id = ModelCommands.Id(symbol), view_id = ModelCommands.Id(view),
                tag_type_id = ModelCommands.Id(host.GetElement(symbol.GetTypeId())), associated = false, layout
            };
        }
    }
}
