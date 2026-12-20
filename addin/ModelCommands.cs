using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Web.Script.Serialization;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitModeler
{
    internal sealed partial class ModelCommands
    {
        const string Owner = "Pranav.RevitModeler";
        const string ReadableNoteTypeName = "Revit MCP - Clear annotation 2.5 mm";
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        readonly Dictionary<string, Tuple<string, object>> completed = new Dictionary<string, Tuple<string, object>>();
        Document current;
        string documentId;

        internal static string Str(Dictionary<string, object> args, string key)
        {
            object value;
            string s = args.TryGetValue(key, out value) ? value as string : null;
            if (string.IsNullOrWhiteSpace(s) || s.Length > 160) throw new ArgumentException("Invalid " + key);
            return s;
        }
        internal static double Number(object value, double min, double max)
        {
            if (!(value is int || value is long || value is double || value is decimal)) throw new ArgumentException("Expected a number.");
            double n = Convert.ToDouble(value, Invariant);
            if (!(n >= min && n <= max)) throw new ArgumentException("Dimension or coordinate outside the supported range.");
            return n;
        }
        static double Metres(double value) { return UnitUtils.ConvertToInternalUnits(value, UnitTypeId.Meters); }
        static double Dimension(Dictionary<string, object> args, string key)
        {
            double n = Number(args[key], 0, 10000);
            if (n == 0) throw new ArgumentException(key + " must be positive.");
            return Metres(n);
        }
        internal static XYZ Point(object value, double z)
        {
            var xy = value as IList;
            if (xy == null || xy.Count != 2) throw new ArgumentException("Expected an XY coordinate pair.");
            return new XYZ(Metres(Number(xy[0], -10000, 10000)), Metres(Number(xy[1], -10000, 10000)), z);
        }
        internal static string Id(Element e) { return e.Id.Value.ToString(Invariant); }
        static List<T> Elements<T>(Document doc) where T : Element
        {
            return new FilteredElementCollector(doc).OfClass(typeof(T)).Cast<T>().ToList();
        }

        internal object Execute(UIApplication app, string tool, Dictionary<string, object> args)
        {
            if (NativeCommands.Supports(tool)) return NativeCommands.Execute(app, tool, args);
            Document doc = app.ActiveUIDocument == null ? null : app.ActiveUIDocument.Document;
            if (doc == null) throw new InvalidOperationException("Open a Revit project first.");
            if (current == null || !current.IsValidObject || !current.Equals(doc))
            {
                current = doc;
                documentId = Guid.NewGuid().ToString("N");
                completed.Clear();
            }
            if (tool == "get_model_context")
                return new {
                    document_id = documentId, title = doc.Title, can_edit = !doc.IsFamilyDocument && !doc.IsReadOnly && !doc.IsModifiable,
                    selection = app.ActiveUIDocument.Selection.GetElementIds().Take(100).Select(doc.GetElement).Select(e => new {
                        id = Id(e), name = e.Name, can_reshape = CanReshapeExtrusion(e as DirectShape)
                    }).ToArray(),
                    levels = Elements<Level>(doc).OrderBy(l => l.ProjectElevation).Select(l => new {
                        id = Id(l), name = l.Name, elevation_m = UnitUtils.ConvertFromInternalUnits(l.ProjectElevation, UnitTypeId.Meters)
                    }).ToArray(),
                    active_view_id = app.ActiveUIDocument.ActiveView == null ? null : Id(app.ActiveUIDocument.ActiveView),
                    floor_plans = Elements<ViewPlan>(doc).Where(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan)
                        .OrderBy(v => v.Name).Select(v => new { id = Id(v), name = v.Name }).ToArray(),
                    wall_types = Elements<WallType>(doc).Where(t => t.Kind == WallKind.Basic).OrderBy(t => t.Name).Select(t => new {
                        id = Id(t), name = t.Name, thickness_mm = UnitUtils.ConvertFromInternalUnits(t.Width, UnitTypeId.Millimeters)
                    }).ToArray()
                };
            if (tool == "resolve_revit_target" && !args.ContainsKey("document_id"))
                return ResolveTarget(doc, args, documentId);
            if (Str(args, "document_id") != documentId) throw new InvalidOperationException("The active project changed. Read the model context again.");
            if (tool == "resolve_revit_target") return ResolveTarget(doc, args, documentId);
            if (tool == "get_draw_catalog") return DrawCommands.Catalog(doc);
            if (tool == "get_electrical_routing_catalog") return ElectricalRoutingCatalog(doc);
            if (tool == "get_structural_framing_types") return FramingTypes(doc);
            if (tool == "get_view_range") return ViewRangeCommands.Get(doc, args);
            if (tool == "get_view_filters") return ViewFilterCommands.Get(doc, args);
            if (tool == "get_graphics_catalog") return ViewGraphicsCommands.Catalogue(doc, args);
            if (tool == "get_view_graphics") return ViewGraphicsCommands.Get(doc, args);
            if (tool == "find_hidden_view_elements") return ViewGraphicsCommands.HiddenElements(doc, args);
            if (tool == "get_canvas_theme") return ViewPreviewCommands.GetCanvas();
            if (tool == "export_view_preview") return ViewPreviewCommands.Export(doc, args);
            if (tool == "get_view_link_display") return ViewLinkDisplayCommands.Get(doc, args);
            if (tool == "get_link_display_flags") return ViewLinkDisplayCommands.GetFlags(doc, args);
            if (tool == "get_annotation_size_options") return AnnotationEdits.Sizes(doc, FloorPlan(doc, args), args);
            if (tool == "get_plan_regions") return ViewRangeCommands.Regions(doc, args);
            if (tool == "measure_element")
                return Measure(GetById(doc, Str(args, "element_id")), app.ActiveUIDocument.ActiveView);
            if (tool == "list_element_references")
                return ListReferences(doc, GetById(doc, Str(args, "element_id")));
            if (tool == "find_linked_rooms")
                return LinkedRoomCommands.Find(doc, args);
            if (tool == "find_spot_elevation_surfaces")
                return SpotElevationCommands.Find(doc, FloorPlan(doc, args), args);
            string op = Str(args, "operation_id");
            string signature = tool + new JavaScriptSerializer().Serialize(new SortedDictionary<string, object>(args, StringComparer.Ordinal));
            Tuple<string, object> prior;
            if (completed.TryGetValue(op, out prior))
            {
                if (prior.Item1 != signature) throw new ArgumentException("This operation_id was used for a different edit.");
                return prior.Item2;
            }
            if (tool == "set_canvas_theme")
            {
                var canvas = new { document_id = documentId, operation_id = op, settings = ViewPreviewCommands.SetCanvas(args) };
                completed.Add(op, Tuple.Create(signature, (object)canvas));
                return canvas;
            }
            if (doc.IsFamilyDocument || doc.IsReadOnly || doc.IsModifiable)
                throw new InvalidOperationException("Open a writable project and finish the current edit mode.");

            if (tool == "open_plan_region_editor")
            {
                object editor = ViewRangeCommands.OpenRegionEditor(app, doc, args);
                completed.Add(op, Tuple.Create(signature, editor));
                return editor;
            }
            if (tool == "activate_view")
            {
                var target = FloorPlan(doc, args);
                app.ActiveUIDocument.ActiveView = target;
                var switched = new { document_id = documentId, operation_id = op,
                    active_view_id = Id(app.ActiveUIDocument.ActiveView), active_view_name = app.ActiveUIDocument.ActiveView.Name };
                completed.Add(op, Tuple.Create(signature, (object)switched));
                return switched;
            }
            var failures = new ModelFailures();
            object result;
            string editName = tool == "create_wall_dimension" ? "dimension walls" : tool.Replace('_', ' ');
            using (var tx = new Transaction(doc, "Modeler: " + editName))
            {
                if (tx.Start() != TransactionStatus.Started) throw new InvalidOperationException("Could not start the Revit transaction.");
                tx.SetFailureHandlingOptions(tx.GetFailureHandlingOptions().SetFailuresPreprocessor(failures)
                    .SetClearAfterRollback(true).SetForcedModalHandling(true));
                result = ApplyEdit(doc, tool, args);
                if (tx.Commit() != TransactionStatus.Committed)
                    throw new InvalidOperationException("Revit rolled back the edit. " + failures.Message);
            }
            var receipt = new { document_id = documentId, operation_id = op, committed = true, elements = result };
            completed.Add(op, Tuple.Create(signature, (object)receipt));
            return receipt;
        }

        static object ApplyEdit(Document doc, string tool, Dictionary<string, object> args)
        {
            switch (tool)
            {
                case "set_view_range": return ViewRangeCommands.Set(doc, args);
                case "set_view_filters": return ViewFilterCommands.Set(doc, args);
                case "set_view_filter_order": return ViewFilterCommands.Order(doc, args);
                case "set_view_graphics": return ViewGraphicsCommands.Set(doc, args);
                case "remove_view_filters": return ViewFilterCommands.Remove(doc, args);
                case "set_link_display_by_host_view": return ViewLinkDisplayCommands.UseHostView(doc, args);
                case "set_link_view_filters_by_host_view": return ViewLinkDisplayCommands.UseHostViewFilters(doc, args);
                case "set_link_display_flags": return ViewLinkDisplayCommands.SetFlags(doc, args);
                case "create_wall_dimension": return DimensionWalls(doc, FloorPlan(doc, args), args);
                case "annotate_element_dimensions": return AnnotateElement(doc, FloorPlan(doc, args), args);
                case "create_reference_dimension": return CreateReferenceDimension(doc, FloorPlan(doc, args), args);
                case "label_room_areas": return LabelRoomAreas(doc, FloorPlan(doc, args), args);
                case "layout_annotations": return AnnotationEdits.Edit(doc, FloorPlan(doc, args), args);
                case "create_text_note": return CreateTextNote(doc, FloorPlan(doc, args), args);
                case "create_room_tag": return CreateRoomTag(doc, FloorPlan(doc, args), args);
                case "create_spot_elevation": return SpotElevationCommands.Create(doc, FloorPlan(doc, args), args);
                case "create_annotation_tag": return AnnotationTagCommands.Create(doc, FloorPlan(doc, args), args);
                case "create_material": return MaterialCommands.Create(doc, args);
                case "assign_material": return MaterialCommands.Assign(doc, args);
                case "create_prismatic_member":
                case "create_round_solid": return CreateAxialSolid(doc, tool, args);
            }

            string levelName = Str(args, "level");
            Level level = Elements<Level>(doc).SingleOrDefault(l => l.Name == levelName);
            if (level == null) throw new ArgumentException("Level not found: " + levelName);
            switch (tool)
            {
                case "create_structural_beam":
                case "create_structural_brace": return PlaceFraming(doc, level, tool, args);
                case "create_cable_tray_run":
                case "create_conduit_run": return CreateElectricalRun(doc, level, tool, args);
                case "create_wall":
                case "draw_wall":
                case "create_rectangular_room": return BuildWalls(doc, level, args, tool == "create_rectangular_room");
                case "draw_door":
                case "draw_window":
                case "draw_component":
                case "draw_column":
                case "draw_floor":
                case "draw_ceiling":
                case "draw_roof": return DrawCommands.Draw(doc, level, tool, args);
                case "create_extrusion":
                case "reshape_extrusion": return Sculpt(doc, level, args, tool == "reshape_extrusion");
                default: throw new ArgumentException("Unknown tool: " + tool);
            }
        }

        internal static Element GetById(Document doc, string idText)
        {
            long id;
            if (!long.TryParse(idText, NumberStyles.None, Invariant, out id) || id <= 0)
                throw new ArgumentException("Invalid element ID.");
            var element = doc.GetElement(new ElementId(id));
            if (element == null) throw new ArgumentException("Element not found: " + idText);
            return element;
        }

        sealed class Measurement
        {
            public string element_id { get; set; }
            public string element_name { get; set; }
            public string source { get; set; }
            public string measurement { get; set; }
            public double x_extent_m { get; set; }
            public double y_extent_m { get; set; }
            public double z_extent_m { get; set; }
            public double[] min_m { get; set; }
            public double[] max_m { get; set; }
            public double[] center_m { get; set; }
        }

        static Measurement Measure(Element element, View activeView)
        {
            var box = element.get_BoundingBox(null);
            string source = "model";
            if (box == null && activeView != null)
            {
                box = element.get_BoundingBox(activeView);
                source = "active_view";
            }
            if (box == null) throw new ArgumentException("This element has no measurable bounding box in the model or active view.");
            var corners = from x in new[] { box.Min.X, box.Max.X }
                from y in new[] { box.Min.Y, box.Max.Y }
                from z in new[] { box.Min.Z, box.Max.Z }
                select box.Transform.OfPoint(new XYZ(x, y, z));
            var points = corners.ToArray();
            double minX = points.Min(p => p.X), maxX = points.Max(p => p.X);
            double minY = points.Min(p => p.Y), maxY = points.Max(p => p.Y);
            double minZ = points.Min(p => p.Z), maxZ = points.Max(p => p.Z);
            return new Measurement { element_id = Id(element), element_name = element.Name, source = source,
                measurement = "model-axis bounding box",
                x_extent_m = UnitUtils.ConvertFromInternalUnits(maxX - minX, UnitTypeId.Meters),
                y_extent_m = UnitUtils.ConvertFromInternalUnits(maxY - minY, UnitTypeId.Meters),
                z_extent_m = UnitUtils.ConvertFromInternalUnits(maxZ - minZ, UnitTypeId.Meters),
                min_m = LinkedRoomCommands.Coordinates(new XYZ(minX, minY, minZ)),
                max_m = LinkedRoomCommands.Coordinates(new XYZ(maxX, maxY, maxZ)),
                center_m = LinkedRoomCommands.Coordinates(new XYZ((minX + maxX) / 2, (minY + maxY) / 2, (minZ + maxZ) / 2)) };
        }

        static object AnnotateElement(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var element = GetById(doc, Str(args, "element_id"));
            if (AnnotationEdits.Automatic(args, !args.ContainsKey("note_xy_m")) &&
                !AnnotationTagCommands.VisibleTarget(doc, view, element, null))
                throw new ArgumentException("Choose an element visible in the target view to automatically place its measurement note.");
            var measurement = Measure(element, view);
            // Keep the text tied to the measured ID and disclose its coordinate convention.
            string label = element.Name + " [" + Id(element) + "]\n"
                + "Model-axis extents (m)\n"
                + "X " + measurement.x_extent_m.ToString("0.###", Invariant)
                + "   Y " + measurement.y_extent_m.ToString("0.###", Invariant)
                + "   Z " + measurement.z_extent_m.ToString("0.###", Invariant);
            var typeId = ReadableNoteType(doc);
            double elevation = view.GenLevel == null ? 0 : view.GenLevel.ProjectElevation;
            var xy = args.ContainsKey("note_xy_m") ? Point(args["note_xy_m"], elevation)
                : AnnotationTagCommands.TargetPoint(element, view, null, elevation);
            var note = PlaceNote(doc, view, xy, label, typeId, false);
            var layout = AnnotationEdits.Arrange(doc, view, args, note, !args.ContainsKey("note_xy_m"));
            return new { text_note_id = Id(note), view_id = Id(view), element_id = Id(element),
                measurement, layout };
        }

        static object LabelRoomAreas(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var typeId = ReadableNoteType(doc);
            var rooms = new FilteredElementCollector(doc, view.Id)
                .OfCategory(BuiltInCategory.OST_Rooms)
                .WhereElementIsNotElementType()
                .Cast<Autodesk.Revit.DB.Architecture.Room>()
                .Where(room => room.LevelId == view.GenLevel.Id && room.Area > 0 && room.Location is LocationPoint)
                .OrderBy(room => room.Number).ThenBy(room => room.Id.Value).ToList();
            if (rooms.Count == 0) throw new InvalidOperationException("No placed, enclosed rooms are visible in this floor plan.");
            var taggedRoomIds = new HashSet<ElementId>(new FilteredElementCollector(doc, view.Id)
                .OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsNotElementType()
                .Cast<Autodesk.Revit.DB.Architecture.RoomTag>().Select(tag => tag.TaggedLocalRoomId));
            var labels = new List<object>();
            var skipped = new List<object>();
            var scene = AnnotationEdits.Automatic(args, true) ? new AnnotationLayout(doc, view) : null;
            foreach (var room in rooms)
            {
                var point = ((LocationPoint)room.Location).Point;
                var area = UnitUtils.ConvertFromInternalUnits(room.Area, UnitTypeId.SquareMeters);
                string name = room.get_Parameter(BuiltInParameter.ROOM_NAME).AsString() ?? room.Name;
                bool tagged = taggedRoomIds.Contains(room.Id);
                string label = tagged ? area.ToString("0.##", Invariant) + " m²"
                    : name + "\r" + area.ToString("0.##", Invariant) + " m²";
                var position = new XYZ(point.X, point.Y, view.GenLevel.ProjectElevation);
                if (tagged) position = OffsetWithinRoom(room, position, view.Scale, -1);
                using (var oneRoom = new SubTransaction(doc))
                {
                    oneRoom.Start();
                    try
                    {
                        var note = PlaceNote(doc, view, position, label, typeId, true);
                        var layout = AnnotationEdits.Arrange(doc, view, args, note, true, AnnotationLayout.InsideRoom(room, null), scene);
                        if (oneRoom.Commit() != TransactionStatus.Committed)
                            throw new InvalidOperationException("Revit rejected the room area note.");
                        if (scene != null) scene.Remember(note);
                        labels.Add(new { room_id = Id(room), text_note_id = Id(note), area_m2 = area, layout });
                    }
                    catch (NoLabelSpace ex)
                    {
                        oneRoom.RollBack();
                        skipped.Add(new { room_id = Id(room), reason = ex.Message });
                    }
                }
            }
            return new { view_id = Id(view), count = labels.Count, labels = labels.ToArray(), skipped };
        }

        static object CreateTextNote(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var value = args["text"] as string;
            if (string.IsNullOrWhiteSpace(value) || value.Length > 2000)
                throw new ArgumentException("Supply text between 1 and 2000 characters.");
            var typeId = ReadableNoteType(doc);
            double elevation = view.GenLevel == null ? 0 : view.GenLevel.ProjectElevation;
            RevitLinkInstance link = null;
            var anchor = args.ContainsKey("anchor_element_id") ? AnnotationTagCommands.AnchorElement(doc, view, args, out link) : null;
            var anchorPoint = anchor == null ? null : AnnotationTagCommands.TargetPoint(anchor, view, link, elevation);
            var xy = args.ContainsKey("note_xy_m") ? Point(args["note_xy_m"], elevation) : anchorPoint;
            string style = TextNoteStyles.Purpose(anchor, args);
            if (style == "tray_callout")
            {
                var end = args.ContainsKey("leader_end_xy_m") ? Point(args["leader_end_xy_m"], elevation) : anchorPoint;
                if (end == null) throw new ArgumentException("A tray callout needs a visible anchor or leader_end_xy_m.");
                return TextNoteStyles.CreateCallout(doc, view, args, value, typeId, xy ?? end, end);
            }
            bool besideSupport = style == "support_label" && anchor != null && AnnotationEdits.Automatic(args, true);
            if (style == "support_label") typeId = TextNoteStyles.NoteType(doc, typeId, false).Id;
            var scene = besideSupport ? new AnnotationLayout(doc, view) : null;
            LabelBox? support = besideSupport ? scene.SupportBounds(anchor, link) : (LabelBox?)null;
            var note = PlaceNote(doc, view, xy, value, typeId, false);
            var layout = AnnotationEdits.Arrange(doc, view, args, note, !args.ContainsKey("note_xy_m"), scene: scene, support: support);
            return new { text_note_id = Id(note), view_id = Id(view), text = value, note_style = style, layout };
        }

        static object CreateRoomTag(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            if (args.ContainsKey("link_instance_id"))
                return LinkedRoomCommands.CreateTag(doc, view, args);
            var room = GetById(doc, Str(args, "room_id")) as Autodesk.Revit.DB.Architecture.Room;
            if (room == null || room.Area <= 0 || !(room.Location is LocationPoint) ||
                view.GenLevel == null || room.LevelId != view.GenLevel.Id ||
                !new FilteredElementCollector(doc, view.Id).OfCategory(BuiltInCategory.OST_Rooms)
                    .WhereElementIsNotElementType().Any(e => e.Id == room.Id))
                throw new ArgumentException("Choose a placed, enclosed room visible in the target floor plan.");
            var position = ((LocationPoint)room.Location).Point;
            // Give an existing modeler area label room to breathe.
            var noteType = Elements<TextNoteType>(doc)
                .FirstOrDefault(t => t.Name == ReadableNoteTypeName);
            bool labelAtCentre = noteType != null && new FilteredElementCollector(doc, view.Id)
                .OfClass(typeof(TextNote)).Cast<TextNote>()
                .Any(note => note.GetTypeId() == noteType.Id &&
                    new XYZ(note.Coord.X, note.Coord.Y, position.Z).DistanceTo(position) < Metres(0.15));
            if (labelAtCentre) position = OffsetWithinRoom(room, position, view.Scale, 1);
            var tag = doc.Create.NewRoomTag(new LinkElementId(room.Id),
                new UV(position.X, position.Y), view.Id);
            if (tag == null)
                throw new InvalidOperationException("Revit could not create a room tag. Load a room tag type into the project.");
            var layout = AnnotationEdits.Arrange(doc, view, args, tag, true, AnnotationLayout.InsideRoom(room, null));
            return new { room_tag_id = Id(tag), room_id = Id(room), view_id = Id(view), layout,
                area_m2 = UnitUtils.ConvertFromInternalUnits(room.Area, UnitTypeId.SquareMeters) };
        }

        static ElementId ReadableNoteType(Document doc)
        {
            var existing = Elements<TextNoteType>(doc).FirstOrDefault(t => t.Name == ReadableNoteTypeName);
            if (existing != null) return existing.Id;
            var defaultId = doc.GetDefaultElementTypeId(ElementTypeGroup.TextNoteType);
            var source = doc.GetElement(defaultId) as TextNoteType;
            if (source == null) throw new InvalidOperationException("Load a text note type into the project.");
            TextNoteType style;
            try { style = source.Duplicate(ReadableNoteTypeName) as TextNoteType; }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                // A project may forbid a new type or already contain a conflicting name.
                // Text placement still works with its existing default type.
                return defaultId;
            }
            if (style == null) throw new InvalidOperationException("Could not create a readable text note type.");
            var size = style.get_Parameter(BuiltInParameter.TEXT_SIZE);
            if (size != null && !size.IsReadOnly) size.Set(UnitUtils.ConvertToInternalUnits(2.5, UnitTypeId.Millimeters));
            var background = style.get_Parameter(BuiltInParameter.TEXT_BACKGROUND);
            if (background != null && !background.IsReadOnly) background.Set((int)TextElementBackground.TBGR_OPAQUE);
            var bold = style.get_Parameter(BuiltInParameter.TEXT_STYLE_BOLD);
            if (bold != null && !bold.IsReadOnly) bold.Set(1);
            return style.Id;
        }

        static TextNote PlaceNote(Document doc, ViewPlan view, XYZ position, string text, ElementId typeId, bool centered)
        {
            using (var options = new TextNoteOptions(typeId))
            {
                options.HorizontalAlignment = centered ? HorizontalTextAlignment.Center : HorizontalTextAlignment.Left;
                options.VerticalAlignment = centered ? VerticalTextAlignment.Middle : VerticalTextAlignment.Top;
                return TextNote.Create(doc, view.Id, position, text.Replace("\r\n", "\r").Replace('\n', '\r'), options);
            }
        }

        static XYZ OffsetWithinRoom(Autodesk.Revit.DB.Architecture.Room room, XYZ location, int scale, int direction)
        {
            // 7 mm on paper separates a two-line note and a room tag at typical plan scales.
            double distance = UnitUtils.ConvertToInternalUnits(7.0 * scale, UnitTypeId.Millimeters);
            foreach (double fraction in new[] { 1.0, 0.75, 0.5 })
                foreach (var candidate in new[] {
                    new XYZ(location.X, location.Y + direction * distance * fraction, location.Z),
                    new XYZ(location.X + distance * fraction, location.Y, location.Z),
                    new XYZ(location.X - distance * fraction, location.Y, location.Z) })
                    if (room.IsPointInRoom(new XYZ(candidate.X, candidate.Y, location.Z + Metres(0.1))))
                        return candidate;
            return location;
        }

        static object ListReferences(Document doc, Element element)
        {
            var found = new List<object>();
            var plane = element as ReferencePlane;
            if (plane != null)
                found.Add(new { kind = "reference_plane", stable_reference = plane.GetReference().ConvertToStableRepresentation(doc) });
            var geometry = element.get_Geometry(new Options { ComputeReferences = true });
            if (geometry != null)
                foreach (var item in geometry)
                {
                    var objects = item is GeometryInstance
                        ? ((GeometryInstance)item).GetSymbolGeometry().Cast<GeometryObject>()
                        : new[] { item };
                    foreach (var obj in objects)
                    {
                        var solid = obj as Solid;
                        if (solid == null) continue;
                        foreach (Face face in solid.Faces)
                        {
                            var planar = face as PlanarFace;
                            if (planar == null || planar.Reference == null) continue;
                            found.Add(new { kind = "planar_face",
                                stable_reference = planar.Reference.ConvertToStableRepresentation(doc),
                                normal = new[] { planar.FaceNormal.X, planar.FaceNormal.Y, planar.FaceNormal.Z } });
                            if (found.Count >= 100) break;
                        }
                        if (found.Count >= 100) break;
                    }
                    if (found.Count >= 100) break;
                }
            return new { element_id = Id(element), references = found.ToArray(), truncated = found.Count >= 100 };
        }

        static object CreateReferenceDimension(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var ids = args["references"] as IList;
            if (ids == null || ids.Count != 2 || Equals(ids[0], ids[1]))
                throw new ArgumentException("Supply two different geometric references.");
            var references = new ReferenceArray();
            foreach (var raw in ids)
            {
                var stable = raw as string;
                if (string.IsNullOrWhiteSpace(stable) || stable.Length > 500)
                    throw new ArgumentException("Invalid geometric reference.");
                var reference = Reference.ParseFromStableRepresentation(doc, stable);
                if (reference == null || doc.GetElement(reference.ElementId) == null)
                    throw new ArgumentException("A dimension reference does not exist in the active project.");
                references.Append(reference);
            }
            double z = view.GenLevel == null ? 0 : view.GenLevel.ProjectElevation;
            var start = Point(args["baseline_start_m"], z);
            var end = Point(args["baseline_end_m"], z);
            if ((end - start).GetLength() < Metres(0.01))
                throw new ArgumentException("The dimension line must be at least 10 mm long.");
            var dimension = doc.Create.NewDimension(view, Line.CreateBound(start, end), references);
            if (dimension == null) throw new InvalidOperationException("Revit could not dimension these references in this floor plan.");
            return new { dimension_id = Id(dimension), view_id = Id(view) };
        }

        static ViewPlan FloorPlan(Document doc, Dictionary<string, object> args)
        {
            string idText = Str(args, "view_id");
            long id;
            if (!long.TryParse(idText, NumberStyles.None, Invariant, out id) || id <= 0)
                throw new ArgumentException("Invalid view ID.");
            var view = doc.GetElement(new ElementId(id)) as ViewPlan;
            if (view == null || view.IsTemplate || view.ViewType != ViewType.FloorPlan)
                throw new ArgumentException("Select an existing, non-template floor plan from get_model_context.");
            return view;
        }

        sealed class WallFace
        {
            internal Reference Reference;
            internal double Position;
        }

        static List<WallFace> Faces(Wall wall, XYZ direction)
        {
            var faces = new List<WallFace>();
            foreach (var side in new[] { ShellLayerType.Interior, ShellLayerType.Exterior })
                foreach (var reference in HostObjectUtils.GetSideFaces(wall, side))
                {
                    var face = wall.GetGeometryObjectFromReference(reference) as PlanarFace;
                    if (face == null || Math.Abs(face.FaceNormal.DotProduct(direction)) < 0.9999) continue;
                    faces.Add(new WallFace { Reference = reference, Position = face.Origin.DotProduct(direction) });
                }
            if (faces.Count == 0) throw new ArgumentException("The walls need straight, parallel, vertical side faces perpendicular to the dimension line.");
            return faces;
        }

        static object DimensionWalls(Document doc, ViewPlan view, Dictionary<string, object> args)
        {
            var ids = args["wall_ids"] as IList;
            if (ids == null || ids.Count != 2 || Equals(ids[0], ids[1])) throw new ArgumentException("Supply two different wall IDs.");
            var walls = new Wall[2];
            for (int i = 0; i < 2; i++)
            {
                long id;
                if (!long.TryParse(ids[i] as string, NumberStyles.None, Invariant, out id) || id <= 0)
                    throw new ArgumentException("Invalid wall ID.");
                walls[i] = doc.GetElement(new ElementId(id)) as Wall;
                if (walls[i] == null || !(walls[i].Location is LocationCurve) ||
                    !(((LocationCurve)walls[i].Location).Curve is Line))
                    throw new ArgumentException("Both IDs must refer to straight walls in the active project.");
            }
            if (walls[0].Id == walls[1].Id) throw new ArgumentException("Supply two different walls.");
            double z = view.GenLevel == null ? 0 : view.GenLevel.ProjectElevation;
            var start = Point(args["baseline_start_m"], z);
            var end = Point(args["baseline_end_m"], z);
            var delta = end - start;
            if (delta.GetLength() < Metres(0.01)) throw new ArgumentException("The dimension line must be at least 10 mm long.");
            var axis = delta.Normalize();
            var first = Faces(walls[0], axis);
            var second = Faces(walls[1], axis);
            var candidates = (from a in first from b in second
                let distance = Math.Abs(a.Position - b.Position)
                where distance > Metres(0.01)
                select new { a, b, distance }).ToList();
            if (candidates.Count == 0) throw new ArgumentException("No distinct parallel wall faces found.");
            bool closest = Str(args, "face_mode") == "closest";
            var pair = closest ? candidates.OrderBy(p => p.distance).First() : candidates.OrderByDescending(p => p.distance).First();
            double startPosition = start.DotProduct(axis), endPosition = end.DotProduct(axis);
            if (pair.a.Position < startPosition - Metres(0.01) || pair.a.Position > endPosition + Metres(0.01) ||
                pair.b.Position < startPosition - Metres(0.01) || pair.b.Position > endPosition + Metres(0.01))
                throw new ArgumentException("The baseline must start before both wall faces and end after both wall faces.");
            var references = new ReferenceArray();
            if (pair.a.Position <= pair.b.Position) { references.Append(pair.a.Reference); references.Append(pair.b.Reference); }
            else { references.Append(pair.b.Reference); references.Append(pair.a.Reference); }
            var created = doc.Create.NewDimension(view, Line.CreateBound(start, end), references);
            if (created == null) throw new InvalidOperationException("Revit could not create the wall dimension in this floor plan.");
            return new { dimension_id = Id(created), view_id = Id(view),
                measured_m = UnitUtils.ConvertFromInternalUnits(pair.distance, UnitTypeId.Meters) };
        }

        sealed class ModelFailures : IFailuresPreprocessor
        {
            internal string Message;
            public FailureProcessingResult PreprocessFailures(FailuresAccessor accessor)
            {
                var messages = accessor.GetFailureMessages();
                if (messages.Count == 0) return FailureProcessingResult.Continue;
                Message = string.Join(" ", messages.Select(m => m.GetDescriptionText()));
                return FailureProcessingResult.ProceedWithRollBack;
            }
        }

        static WallType WallTypeFor(Document doc, double mm)
        {
            double width = UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);
            var basics = Elements<WallType>(doc).Where(t => t.Kind == WallKind.Basic).OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
            var exact = basics.FirstOrDefault(t => Math.Abs(t.Width - width) < 1e-8);
            if (exact != null) return exact;
            if (basics.Count == 0) throw new InvalidOperationException("Load a basic wall type into the project.");
            string name = "Claude Basic " + mm.ToString("G15", Invariant) + " mm";
            var type = (WallType)basics[0].Duplicate(name);
            var layer = new CompoundStructureLayer(width, MaterialFunctionAssignment.Structure, ElementId.InvalidElementId);
            type.SetCompoundStructure(CompoundStructure.CreateSimpleCompoundStructure(new[] { layer }));
            return type;
        }
        static Wall AddWall(Document doc, Level level, WallType type, double height, XYZ start, XYZ end)
        {
            return Wall.Create(doc, Line.CreateBound(start, end), type.Id, level.Id, height, 0, false, false);
        }
        static object BuildWalls(Document doc, Level level, Dictionary<string, object> args, bool room)
        {
            double height = Dimension(args, "height_m");
            var type = WallTypeFor(doc, Number(args["thickness_mm"], 1, 5000));
            double z = level.ProjectElevation;
            if (!room)
            {
                var start = Point(args["start_m"], z);
                var end = Point(args["end_m"], z);
                if (start.DistanceTo(end) < Metres(0.05))
                    throw new ArgumentException("A wall centreline must be at least 50 mm long.");
                var wall = AddWall(doc, level, type, height, start, end);
                return new { wall_id = Id(wall), wall_type_id = Id(type) };
            }
            var origin = Point(args["origin_m"], z);
            double w = Dimension(args, "width_m"), d = Dimension(args, "depth_m"), half = type.Width / 2;
            double left = origin.X - half, bottom = origin.Y - half;
            double right = origin.X + w + half, top = origin.Y + d + half;
            var corners = new[] { new XYZ(left, bottom, z), new XYZ(right, bottom, z), new XYZ(right, top, z), new XYZ(left, top, z) };
            var walls = new List<Wall>();
            for (int i = 0; i < 4; i++) walls.Add(AddWall(doc, level, type, height, corners[i], corners[(i + 1) % 4]));
            doc.Regenerate();
            var placed = doc.Create.NewRoom(level, new UV(origin.X + w / 2, origin.Y + d / 2));
            if (placed == null) throw new InvalidOperationException("Revit could not place a room at the requested location.");
            placed.get_Parameter(BuiltInParameter.ROOM_NAME).Set(Str(args, "name"));
            doc.Regenerate();
            var boundaries = placed.GetBoundarySegments(new SpatialElementBoundaryOptions());
            var expected = new HashSet<ElementId>(walls.Select(wall => wall.Id));
            if (placed.Area <= 0 || boundaries == null || boundaries.Count != 1 ||
                !expected.SetEquals(boundaries[0].Select(segment => segment.ElementId)))
                throw new InvalidOperationException("The four new walls did not enclose the requested room. Check for existing elements, the computation height and phase.");
            return new { room_id = Id(placed), wall_ids = walls.Select(Id).ToArray(), wall_type_id = Id(type),
                area_m2 = UnitUtils.ConvertFromInternalUnits(placed.Area, UnitTypeId.SquareMeters) };
        }

        static object Sculpt(Document doc, Level level, Dictionary<string, object> args, bool replace)
        {
            var profile = args["profile_m"] as IList;
            if (profile == null || profile.Count < 3 || profile.Count > 128) throw new ArgumentException("Use 3 to 128 polygon vertices.");
            double z = level.ProjectElevation + Metres(Number(args["base_offset_m"], -10000, 10000));
            var points = profile.Cast<object>().Select(v => Point(v, z)).ToArray();
            var loop = new CurveLoop();
            for (int i = 0; i < points.Length; i++)
                loop.Append(Line.CreateBound(points[i], points[(i + 1) % points.Length]));
            var solid = GeometryCreationUtilities.CreateExtrusionGeometry(new[] { loop }, XYZ.BasisZ, Dimension(args, "height_m"));
            if (!replace) return NewSolid(doc, args, solid, "");
            var shape = GetById(doc, Str(args, "element_id")) as DirectShape;
            if (!CanReshapeExtrusion(shape)) throw new ArgumentException("Select an extrusion created by this modeler in this project.");
            return SetSolid(shape, solid);
        }

        static bool CanReshapeExtrusion(DirectShape shape)
        {
            return shape != null && shape.ApplicationId == Owner &&
                !(shape.ApplicationDataId ?? "").StartsWith("axial:", StringComparison.Ordinal);
        }

        static object NewSolid(Document doc, Dictionary<string, object> args, Solid solid, string dataPrefix)
        {
            var shape = DirectShape.CreateElement(doc, new ElementId(BuiltInCategory.OST_GenericModel));
            shape.ApplicationId = Owner;
            shape.ApplicationDataId = dataPrefix + Guid.NewGuid().ToString("N");
            shape.Name = Str(args, "name");
            return SetSolid(shape, solid);
        }

        static object SetSolid(DirectShape shape, Solid solid)
        {
            shape.SetShape(new GeometryObject[] { solid });
            return new { element_id = Id(shape), name = shape.Name, volume_m3 = UnitUtils.ConvertFromInternalUnits(solid.Volume, UnitTypeId.CubicMeters) };
        }
    }
}
