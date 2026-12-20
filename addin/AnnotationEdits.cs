using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitModeler
{
    internal static class AnnotationEdits
    {
        internal static bool Automatic(Dictionary<string, object> args, bool defaultAuto)
        {
            return args.ContainsKey("placement") ? ModelCommands.Str(args, "placement") == "auto" : defaultAuto;
        }

        static double Height(TextNoteType type)
        {
            return UnitUtils.ConvertFromInternalUnits(type.get_Parameter(BuiltInParameter.TEXT_SIZE).AsDouble(), UnitTypeId.Millimeters);
        }

        internal static TextNoteType SizedType(Document doc, TextNoteType source, double mm)
        {
            if (Math.Abs(Height(source) - mm) < 1e-7) return source;
            const string prefix = "Revit MCP text ";
            // Resolve our own variants back to the original type so increasing
            // and decreasing a note repeatedly reuses the same set of styles.
            if (source.Name.StartsWith(prefix, StringComparison.Ordinal))
            {
                long baseId;
                if (long.TryParse(source.Name.Substring(prefix.Length).Split(' ')[0], out baseId))
                    source = doc.GetElement(new ElementId(baseId)) as TextNoteType ?? source;
            }
            if (Math.Abs(Height(source) - mm) < 1e-7) return source;
            string name = prefix + ModelCommands.Id(source) + " - " + mm.ToString("R", CultureInfo.InvariantCulture) + " mm";
            var existing = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
                .FirstOrDefault(t => t.Name == name);
            if (existing != null)
            {
                if (Math.Abs(Height(existing) - mm) > 1e-7)
                    throw new InvalidOperationException("A text style with this name already exists at another size: " + name);
                return existing;
            }
            var type = (TextNoteType)source.Duplicate(name);
            var size = type.get_Parameter(BuiltInParameter.TEXT_SIZE);
            if (size.IsReadOnly || !size.Set(UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters)))
                throw new InvalidOperationException("This text style does not allow changing the printed height.");
            return type;
        }

        static void ApplyType(Element e, ElementId typeId)
        {
            if (e.GetTypeId() == typeId) return;
            if (!e.IsValidType(typeId)) throw new ArgumentException("The requested annotation type is incompatible with this element.");
            if (e.ChangeTypeId(typeId) != ElementId.InvalidElementId)
                throw new InvalidOperationException("Revit would replace this annotation. Its existing ID must be preserved.");
        }

        static double Size(Dictionary<string, object> args, string key)
        {
            return ModelCommands.Number(args[key], 0.5, 25);
        }

        internal static object Arrange(Document doc, ViewPlan view, Dictionary<string, object> args,
            Element e, bool defaultAuto, Func<XYZ, bool> inRoom = null, AnnotationLayout scene = null, XYZ target = null,
            LabelBox? support = null)
        {
            bool auto = Automatic(args, defaultAuto);
            var note = e as TextNote;
            if (note == null && (args.ContainsKey("text_size_mm") || args.ContainsKey("min_text_size_mm")))
                throw new ArgumentException("For a family label, choose a compatible annotation type with the desired size.");
            if (note != null && (args.ContainsKey("annotation_type_id") || args.ContainsKey("fallback_type_id")))
                throw new ArgumentException("Set text_size_mm to resize a text note.");
            if (auto && scene == null) scene = new AnnotationLayout(doc, view);
            doc.Regenerate();
            var source = doc.GetElement(e.GetTypeId());
            double height = note == null ? 0 : args.ContainsKey("text_size_mm") ? Size(args, "text_size_mm") : Height((TextNoteType)source);
            double minimum = args.ContainsKey("min_text_size_mm") ? Size(args, "min_text_size_mm")
                : note != null && !args.ContainsKey("text_size_mm") ? Math.Min(height, 2) : height;
            if (minimum > height) throw new ArgumentException("The minimum printed text height exceeds the starting height.");
            var familyType = args.ContainsKey("annotation_type_id")
                ? ModelCommands.GetById(doc, ModelCommands.Str(args, "annotation_type_id")).Id : source.Id;
            bool useFallback = false;
            while (true)
            {
                using (var trial = new SubTransaction(doc))
                {
                    trial.Start();
                    try
                    {
                        if (note != null) ApplyType(note, SizedType(doc, (TextNoteType)source, height).Id);
                        else ApplyType(e, familyType);
                        if (support.HasValue && e is IndependentTag)
                        {
                            var tag = (IndependentTag)e;
                            if (tag.HasLeader) tag.HasLeader = false;
                            if (tag.TagOrientation != TagOrientation.Horizontal) tag.TagOrientation = TagOrientation.Horizontal;
                        }
                        doc.Regenerate();
                        if (auto) scene.Place(e, inRoom, target, support);
                        if (trial.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit rejected this annotation layout.");
                    }
                    catch (NoLabelSpace)
                    {
                        trial.RollBack();
                        if (note != null && height > minimum + 1e-7) height = Math.Max(minimum, height - 0.5);
                        else if (!useFallback && args.ContainsKey("fallback_type_id"))
                        {
                            familyType = ModelCommands.GetById(doc, ModelCommands.Str(args, "fallback_type_id")).Id;
                            useFallback = true;
                        }
                        else throw;
                        continue;
                    }
                }
                var p = AnnotationLayout.Position(e);
                return new {
                    annotation_id = ModelCommands.Id(e), placement = auto ? "auto" : "exact",
                    position_xy_m = new[] { LinkedRoomCommands.Metres(p.X), LinkedRoomCommands.Metres(p.Y) },
                    type_id = ModelCommands.Id(doc.GetElement(e.GetTypeId())),
                    text_size_mm = note == null ? (double?)null : Height((TextNoteType)doc.GetElement(e.GetTypeId())),
                    used_fallback_type = useFallback
                };
            }
        }

        static XYZ TaggedPoint(Document doc, ViewPlan view, Element e, Dictionary<string, object> args,
            AnnotationLayout scene, out Func<XYZ, bool> inRoom, out LabelBox? support)
        {
            inRoom = null;
            support = null;
            var roomTag = e as RoomTag;
            var tag = e as IndependentTag;
            if (roomTag == null && tag == null) return null;
            if ((roomTag != null && roomTag.IsOrphaned) || (tag != null && tag.IsOrphaned))
                throw new ArgumentException("Cannot determine the target of an orphaned tag.");
            var ids = roomTag != null ? new[] { roomTag.TaggedRoomId } : tag.GetTaggedElementIds().ToArray();
            if (ids.Length != 1) return null; // No single target for a multi-reference tag.
            var id = ids[0];
            var link = doc.GetElement(id.LinkInstanceId) as RevitLinkInstance;
            var source = link == null ? doc : link.GetLinkDocument();
            var target = source == null ? null : source.GetElement(link == null ? id.HostElementId : id.LinkedElementId);
            if (target == null) throw new ArgumentException("Load the tagged element before using automatic placement.");
            if (target is Room) inRoom = AnnotationLayout.InsideRoom((Room)target, link);
            if (tag != null && AnnotationTagCommands.UseSupportLayout(target, args))
            {
                support = scene.SupportBounds(target, link);
                return AnnotationTagCommands.TargetPoint(target, view, link, AnnotationLayout.Position(e).Z);
            }
            return AnnotationTagCommands.TargetPoint(target, view, link, AnnotationLayout.Position(e).Z);
        }

        internal static object Sizes(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var e = ModelCommands.GetById(doc, ModelCommands.Str(args, "annotation_id"));
            if (e.OwnerViewId != view.Id) throw new ArgumentException("The annotation belongs to another view.");
            AnnotationLayout.Position(e);
            var type = (ElementType)doc.GetElement(e.GetTypeId());
            var valid = e is TextNote ? new ElementType[0] : e.GetValidTypes().Select(doc.GetElement)
                .OfType<ElementType>().OrderBy(t => t.FamilyName).ThenBy(t => t.Name).ToArray();
            return new { annotation_id = ModelCommands.Id(e), current_type_id = ModelCommands.Id(type),
                current_type_name = type.Name, text_size_mm = e is TextNote ? (double?)Height((TextNoteType)type) : null,
                compatible_types = valid.Select(t => new { type_id = ModelCommands.Id(t), family = t.FamilyName, name = t.Name }).ToArray() };
        }

        internal static object Edit(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var ids = (IList)args["annotation_ids"];
            bool auto = Automatic(args, true);
            var scene = auto ? new AnnotationLayout(doc, view) : null;
            var visible = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id).WhereElementIsNotElementType().ToElementIds());
            var applied = new List<object>();
            var skipped = new List<object>();
            foreach (string id in ids.Cast<string>().Distinct())
            {
                Element e;
                object result;
                try
                {
                    e = ModelCommands.GetById(doc, id);
                    if (e.OwnerViewId != view.Id || !visible.Contains(e.Id) || e.Pinned)
                        throw new ArgumentException("Pinned, hidden, or owned by another view.");
                    AnnotationLayout.Position(e);
                    Func<XYZ, bool> inRoom = null;
                    LabelBox? support = null;
                    var target = auto ? TaggedPoint(doc, view, e, args, scene, out inRoom, out support) : null;
                    using (var item = new SubTransaction(doc))
                    {
                        item.Start();
                        result = Arrange(doc, view, args, e, true, inRoom, scene, target, support);
                        if (item.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit rejected the annotation edit.");
                    }
                }
                catch (NoLabelSpace ex) { skipped.Add(new { annotation_id = id, reason = ex.Message }); continue; }
                catch (ArgumentException ex) { skipped.Add(new { annotation_id = id, reason = ex.Message }); continue; }
                if (scene != null) scene.Remember(e);
                applied.Add(result);
            }
            return new { view_id = ModelCommands.Id(view), applied, skipped };
        }
    }
}
