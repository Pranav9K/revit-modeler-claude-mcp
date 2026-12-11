using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;

namespace RevitModeler
{
    internal static class LinkedRoomCommands
    {
        static bool Matches(string value, string query)
        {
            return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static double Metres(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Meters);
        }

        internal static double[] Coordinates(XYZ point)
        {
            return new[] { Metres(point.X), Metres(point.Y), Metres(point.Z) };
        }

        internal static RevitLinkInstance LinkFromId(Document document, string id)
        {
            var link = ModelCommands.GetById(document, id) as RevitLinkInstance;
            if (link == null) throw new ArgumentException("Choose a Revit link instance ID from the host model.");
            if (link.GetLinkDocument() == null) throw new InvalidOperationException("The selected link is unloaded.");
            return link;
        }

        internal static object CreateTag(Document host, ViewPlan view, Dictionary<string, object> args)
        {
            var link = LinkFromId(host, ModelCommands.Str(args, "link_instance_id"));
            if (link.IsHidden(view) || view.GetCategoryHidden(new ElementId(BuiltInCategory.OST_RoomTags)))
                throw new InvalidOperationException("Show the Revit link and Room Tags category in the target floor plan.");
            var source = link.GetLinkDocument();
            var room = ModelCommands.GetById(source, ModelCommands.Str(args, "room_id")) as Room;
            var location = room == null ? null : room.Location as LocationPoint;
            if (location == null || room.Area <= 0)
                throw new ArgumentException("Choose a placed, enclosed linked Room from find_linked_rooms.");

            var tags = new FilteredElementCollector(host)
                .OfCategory(BuiltInCategory.OST_RoomTags).WhereElementIsNotElementType().OfType<RoomTag>();
            var tagInView = tags.FirstOrDefault(tag =>
                tag.OwnerViewId == view.Id && IsRoomTagFor(tag, link.Id, room.Id));
            bool alreadyTagged = tagInView != null;
            if (!alreadyTagged)
            {
                var locationInHost = link.GetTotalTransform().OfPoint(location.Point);
                tagInView = host.Create.NewRoomTag(new LinkElementId(link.Id, room.Id),
                    new UV(locationInHost.X, locationInHost.Y), view.Id);
                if (tagInView == null)
                    throw new InvalidOperationException("Revit could not create a Room Tag. Check the linked room's visibility and the loaded Room Tag families.");
                host.Regenerate();
                if (!IsRoomTagFor(tagInView, link.Id, room.Id))
                    throw new InvalidOperationException("Revit could not associate the tag with the linked room in this view.");
            }
            var layout = !alreadyTagged || args.ContainsKey("placement") || args.ContainsKey("annotation_type_id") || args.ContainsKey("fallback_type_id")
                ? AnnotationEdits.Arrange(host, view, args, tagInView, true, AnnotationLayout.InsideRoom(room, link)) : null;
            return new {
                room_tag_id = ModelCommands.Id(tagInView), room_id = ModelCommands.Id(room),
                link_instance_id = ModelCommands.Id(link), view_id = ModelCommands.Id(view),
                area_m2 = UnitUtils.ConvertFromInternalUnits(room.Area, UnitTypeId.SquareMeters),
                already_tagged = alreadyTagged, layout
            };
        }

        static bool IsRoomTagFor(RoomTag tag, ElementId linkId, ElementId roomId)
        {
            if (tag.IsOrphaned) return false;
            var target = tag.TaggedRoomId;
            return target != null && target.LinkInstanceId == linkId && target.LinkedElementId == roomId;
        }

        internal static object Find(Document host, Dictionary<string, object> args)
        {
            const int limit = 50;
            string query = ModelCommands.Str(args, "query").Trim();
            bool searchNotes = args.ContainsKey("include_text_notes") && (bool)args["include_text_notes"];
            var links = args.ContainsKey("link_instance_id")
                ? new[] { LinkFromId(host, ModelCommands.Str(args, "link_instance_id")) }
                : new FilteredElementCollector(host).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToArray();
            if (args.ContainsKey("link_name_contains"))
            {
                string linkName = ModelCommands.Str(args, "link_name_contains").Trim();
                links = links.Where(link => Matches(link.Name, linkName)).ToArray();
            }
            var rooms = new List<object>();
            var notes = new List<object>();
            var searched = new List<object>();
            bool roomsTruncated = false;
            bool notesTruncated = false;
            foreach (var link in links)
            {
                var linkId = ModelCommands.Id(link);
                var linked = link.GetLinkDocument();
                searched.Add(new { link_instance_id = linkId, name = link.Name, loaded = linked != null });
                if (linked == null) continue;
                var toHost = link.GetTotalTransform();
                if (!roomsTruncated)
                {
                    var elements = new FilteredElementCollector(linked).OfCategory(BuiltInCategory.OST_Rooms)
                        .WhereElementIsNotElementType().OfType<Room>();
                    foreach (var room in elements)
                    {
                        var nameParameter = room.get_Parameter(BuiltInParameter.ROOM_NAME);
                        string name = nameParameter == null ? null : nameParameter.AsString();
                        if (!Matches(name, query) && !Matches(room.Number, query)) continue;
                        var location = room.Location as LocationPoint;
                        if (location == null) continue;
                        var area = room.Area;
                        if (area <= 0) continue;
                        if (rooms.Count == limit) { roomsTruncated = true; break; }
                        var phaseParameter = room.get_Parameter(BuiltInParameter.ROOM_PHASE);
                        rooms.Add(new {
                            link_instance_id = linkId, linked_document = linked.Title,
                            room_id = ModelCommands.Id(room), name = name, number = room.Number,
                            linked_level = room.Level == null ? null : room.Level.Name,
                            linked_phase = phaseParameter == null ? null : phaseParameter.AsValueString(),
                            area_m2 = UnitUtils.ConvertFromInternalUnits(area, UnitTypeId.SquareMeters),
                            host_point_m = Coordinates(toHost.OfPoint(location.Point))
                        });
                    }
                }
                if (searchNotes && !notesTruncated)
                {
                    var elements = new FilteredElementCollector(linked).OfClass(typeof(TextNote)).Cast<TextNote>();
                    foreach (var note in elements)
                    {
                        if (!Matches(note.Text, query)) continue;
                        if (notes.Count == limit) { notesTruncated = true; break; }
                        var linkedView = linked.GetElement(note.OwnerViewId);
                        notes.Add(new {
                            link_instance_id = linkId, linked_document = linked.Title,
                            note_id = ModelCommands.Id(note),
                            text = note.Text.Length <= 500 ? note.Text : note.Text.Substring(0, 500),
                            linked_view = linkedView == null ? null : linkedView.Name,
                            host_point_m = Coordinates(toHost.OfPoint(note.Coord))
                        });
                    }
                }
            }
            return new {
                query = query, rooms = rooms, text_notes = notes, links = searched,
                rooms_truncated = roomsTruncated, text_notes_truncated = notesTruncated
            };
        }
    }
}
