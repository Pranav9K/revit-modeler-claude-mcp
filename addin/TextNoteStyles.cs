using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static class TextNoteStyles
    {
        internal static string Purpose(Element anchor, Dictionary<string, object> args)
        {
            if (args.ContainsKey("note_style")) return ModelCommands.Str(args, "note_style");
            if (args.ContainsKey("leader_end_xy_m")) return "tray_callout";
            if (anchor == null) return "plain";
            if (AnnotationTagCommands.UseSupportLayout(anchor, args)) return "support_label";
            var category = anchor.Category;
            if (category != null && (category.Id.Value == (long)BuiltInCategory.OST_CableTray ||
                category.Id.Value == (long)BuiltInCategory.OST_CableTrayFitting)) return "tray_callout";
            return "plain";
        }

        internal static TextNoteType NoteType(Document doc, ElementId sourceId, bool callout)
        {
            string name = callout ? "Revit MCP - Red tray callout" : "Revit MCP - Support label";
            var existing = new FilteredElementCollector(doc).OfClass(typeof(TextNoteType)).Cast<TextNoteType>()
                .FirstOrDefault(type => type.Name == name);
            if (existing != null) return existing;
            var typeCopy = (TextNoteType)((TextNoteType)doc.GetElement(sourceId)).Duplicate(name);
            typeCopy.get_Parameter(BuiltInParameter.TEXT_BOX_VISIBILITY).Set(callout ? 1 : 0);
            var color = typeCopy.get_Parameter(BuiltInParameter.LINE_COLOR) ?? typeCopy.get_Parameter(BuiltInParameter.TEXT_COLOR);
            if (color == null || color.IsReadOnly) throw new InvalidOperationException("The text note type has no writable color parameter.");
            color.Set(callout ? 255 : 0); // Revit stores red in the low byte of the color integer.
            typeCopy.get_Parameter(BuiltInParameter.TEXT_STYLE_BOLD).Set(0);
            if (callout) typeCopy.get_Parameter(BuiltInParameter.LEADER_OFFSET_SHEET)
                .Set(UnitUtils.ConvertToInternalUnits(0.5, UnitTypeId.Millimeters));
            return typeCopy;
        }

        internal static object CreateCallout(Document doc, ViewPlan view, Dictionary<string, object> args,
            string text, ElementId sourceType, XYZ xy, XYZ end)
        {
            var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            if (lines.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Supply one nonempty line per callout row.");
            bool hasXY = args.ContainsKey("note_xy_m");
            bool auto = AnnotationEdits.Automatic(args, !hasXY);
            var scene = auto ? new AnnotationLayout(doc, view) : null;
            var style = NoteType(doc, sourceType, true);
            double height = args.ContainsKey("text_size_mm") ? ModelCommands.Number(args["text_size_mm"], 0.5, 25)
                : UnitUtils.ConvertFromInternalUnits(style.get_Parameter(BuiltInParameter.TEXT_SIZE).AsDouble(), UnitTypeId.Millimeters);
            double minimum = args.ContainsKey("min_text_size_mm") ? ModelCommands.Number(args["min_text_size_mm"], 0.5, 25)
                : args.ContainsKey("text_size_mm") ? height : Math.Min(2, height);
            if (minimum > height) throw new ArgumentException("Minimum text height exceeds the starting height.");
            while (true)
            {
                using (var trial = new SubTransaction(doc))
                {
                    trial.Start();
                    try
                    {
                        var type = AnnotationEdits.SizedType(doc, style, height);
                        var result = PlaceRows(doc, view, lines, text, type, height, xy, end, hasXY, scene);
                        if (trial.Commit() != TransactionStatus.Committed) throw new InvalidOperationException("Revit rejected the tray callout.");
                        return result;
                    }
                    catch (NoLabelSpace)
                    {
                        trial.RollBack();
                        if (height <= minimum + 1e-7) throw;
                        height = Math.Max(minimum, height - 0.5);
                    }
                }
            }
        }

        static object PlaceRows(Document doc, ViewPlan view, string[] lines, string text, TextNoteType type,
            double height, XYZ xy, XYZ end, bool hasXY, AnnotationLayout scene)
        {
            var right = view.RightDirection.Normalize();
            var up = view.UpDirection.Normalize();
            var rows = new List<TextNote>();
            using (var options = new TextNoteOptions(type.Id))
            {
                options.HorizontalAlignment = HorizontalTextAlignment.Right;
                options.VerticalAlignment = VerticalTextAlignment.Top;
                foreach (string line in lines) rows.Add(TextNote.Create(doc, view.Id, xy, line, options));
            }
            doc.Regenerate();
            double width = Math.Min(TextElement.GetMaximumAllowedWidth(doc, type.Id),
                Math.Max(rows.Max(row => row.Width) + UnitUtils.ConvertToInternalUnits(0.1, UnitTypeId.Millimeters),
                    TextElement.GetMinimumAllowedWidth(doc, type.Id)));
            foreach (var row in rows) row.Width = width;
            doc.Regenerate();
            double padding = type.get_Parameter(BuiltInParameter.LEADER_OFFSET_SHEET).AsDouble() * view.Scale;
            var heights = rows.Select(row => row.Height * view.Scale + 2 * padding).ToArray();
            double blockWidth = width * view.Scale + 2 * padding;
            double blockHeight = heights.Sum();
            double paperMm = UnitUtils.ConvertToInternalUnits(view.Scale, UnitTypeId.Millimeters);
            // Explicit XY is the upper right corner of the frame. Otherwise
            // start with the middle of its right edge facing the tray.
            var corner = hasXY ? xy : end - right * (6 * paperMm) + up * (blockHeight / 2);
            double x = corner.DotProduct(right), y = corner.DotProduct(up);
            var frame = new LabelBox(x - blockWidth, y - blockHeight, x, y);
            if (scene != null)
            {
                var shift = scene.CalloutShift(frame, end);
                corner += right * shift[0] + up * shift[1];
                frame = frame.Shift(shift[0], shift[1]);
            }
            double endX = end.DotProduct(right);
            if (endX >= frame.Left && endX <= frame.Right)
                throw new ArgumentException("Place the callout to one side of its leader endpoint.");
            var rowCorner = corner - right * padding - up * padding;
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].Coord = rowCorner;
                rowCorner -= up * heights[i];
            }
            doc.Regenerate();
            var middle = rows[rows.Count / 2];
            bool onRight = endX > frame.Right;
            if (onRight) middle.LeaderRightAttachment = LeaderAtachement.Midpoint;
            else middle.LeaderLeftAttachment = LeaderAtachement.Midpoint;
            var leader = middle.AddLeader(onRight ? TextNoteLeaderTypes.TNLT_STRAIGHT_R : TextNoteLeaderTypes.TNLT_STRAIGHT_L);
            leader.End = end;
            var attachment = leader.Anchor;
            double run = (end - attachment).DotProduct(right);
            leader.Elbow = attachment + right * (Math.Sign(run) * Math.Min(Math.Abs(run) / 2, 3 * paperMm));
            return new { text_note_id = ModelCommands.Id(rows[0]), text_note_ids = rows.Select(ModelCommands.Id).ToArray(),
                leader_note_id = ModelCommands.Id(middle), text, view_id = ModelCommands.Id(view), note_style = "tray_callout",
                layout = new { annotation_id = ModelCommands.Id(rows[0]), placement = scene == null ? "exact" : "auto",
                    position_xy_m = new[] { LinkedRoomCommands.Metres(corner.X), LinkedRoomCommands.Metres(corner.Y) },
                    type_id = ModelCommands.Id(type), text_size_mm = height, used_fallback_type = false } };
        }
    }
}
