using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static class SpotElevationCommands
    {
        static readonly BuiltInCategory[] SurfaceCategories = {
            BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_Ceilings,
            BuiltInCategory.OST_Parts, BuiltInCategory.OST_GenericModel,
            BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_StructuralFraming
        };

        sealed class Surface
        {
            public string element_id { get; set; }
            public string element_name { get; set; }
            public string category { get; set; }
            public string link_instance_id { get; set; }
            public string linked_document { get; set; }
            public string surface_reference { get; set; }
            public double[] host_point_m { get; set; }
            public bool in_view_candidates { get; set; }
        }

        sealed class Hit
        {
            internal Reference Reference;
            internal string StableReference;
            internal XYZ HostPoint;
        }

        sealed class FaceCandidate
        {
            internal Face Face;
            internal Reference Reference;
            internal Transform ToHost;
        }

        static FilteredElementCollector SurfaceElements(FilteredElementCollector collector)
        {
            return collector.WherePasses(new ElementMulticategoryFilter(SurfaceCategories))
                .WhereElementIsNotElementType();
        }

        static FilteredElementCollector ViewElements(Document host, ViewPlan view, RevitLinkInstance link)
        {
            return SurfaceElements(link == null
                ? new FilteredElementCollector(host, view.Id)
                : new FilteredElementCollector(host, view.Id, link.Id));
        }

        static IEnumerable<FaceCandidate> SolidFaces(GeometryElement geometry, Transform toHost)
        {
            if (geometry == null) yield break;
            foreach (GeometryObject item in geometry)
            {
                var solid = item as Solid;
                if (solid != null)
                    foreach (Face face in solid.Faces)
                        yield return new FaceCandidate { Face = face, Reference = face.Reference, ToHost = toHost };
                var instance = item as GeometryInstance;
                if (instance != null)
                {
                    // Untransformed symbol geometry preserves references that can host annotations.
                    var transform = toHost.Multiply(instance.Transform);
                    foreach (var face in SolidFaces(instance.GetSymbolGeometry(), transform))
                        yield return face;
                }
            }
        }

        static IEnumerable<FaceCandidate> CandidateFaces(Element element, Transform toHost)
        {
            // Preserve the direct top-face references used by the original floor search.
            if (element is Floor || element is RoofBase || element is Ceiling)
            {
                foreach (var reference in TopFaceReferences((HostObject)element))
                {
                    var face = element.GetGeometryObjectFromReference(reference) as Face;
                    if (face != null)
                        yield return new FaceCandidate { Face = face, Reference = reference, ToHost = toHost };
                }
            }
            var geometry = element.get_Geometry(new Options { ComputeReferences = true, DetailLevel = ViewDetailLevel.Fine });
            foreach (var face in SolidFaces(geometry, toHost))
                yield return face;
        }

        static IList<Reference> TopFaceReferences(HostObject element)
        {
            try { return HostObjectUtils.GetTopFaces(element); }
            catch (Autodesk.Revit.Exceptions.ArgumentException) { return new Reference[0]; }
        }

        static bool BoxCouldIntersect(Element element, XYZ hostPoint, Transform toHost)
        {
            var box = element.get_BoundingBox(null);
            if (box == null) return true;
            var toBox = toHost.Multiply(box.Transform).Inverse;
            var origin = toBox.OfPoint(hostPoint);
            var direction = toBox.OfVector(XYZ.BasisZ);
            // Tilted boxes need a full intersection. Let the exact face test decide.
            if (Math.Abs(direction.X) > 1e-10 || Math.Abs(direction.Y) > 1e-10) return true;
            const double tolerance = 1e-5; // internal feet
            return origin.X >= box.Min.X - tolerance && origin.X <= box.Max.X + tolerance &&
                origin.Y >= box.Min.Y - tolerance && origin.Y <= box.Max.Y + tolerance;
        }

        static IEnumerable<Hit> FacesAt(Element element, XYZ hostPoint, Transform toHost)
        {
            if (!BoxCouldIntersect(element, hostPoint, toHost)) yield break;
            var seen = new HashSet<Tuple<string, double>>();
            foreach (var candidate in CandidateFaces(element, toHost))
            {
                var face = candidate.Face;
                var reference = candidate.Reference;
                if (reference == null || reference.ElementId != element.Id) continue;
                string stable = reference.ConvertToStableRepresentation(element.Document);
                if (string.IsNullOrEmpty(stable) || stable.Length > 1024) continue;
                var faceToHost = candidate.ToHost;
                var toFace = faceToHost.Inverse;
                var ray = Line.CreateUnbound(toFace.OfPoint(hostPoint), toFace.OfVector(XYZ.BasisZ));
                IntersectionResultArray hits;
                if (face.Intersect(ray, out hits) != SetComparisonResult.Overlap || hits == null)
                    continue;
                foreach (IntersectionResult hit in hits)
                {
                    // Ignore underside and vertical faces. Elevation is taken from the exact trimmed face.
                    if (faceToHost.OfVector(face.ComputeNormal(hit.UVPoint)).Z <= 1e-6) continue;
                    var point = faceToHost.OfPoint(hit.XYZPoint);
                    if (seen.Add(Tuple.Create(stable, Math.Round(point.Z, 6))))
                        yield return new Hit { Reference = reference, StableReference = stable, HostPoint = point };
                }
            }
        }

        static IEnumerable<Surface> Search(IEnumerable<Element> elements, RevitLinkInstance link,
            XYZ xy, bool inViewCandidates)
        {
            var toHost = link == null ? Transform.Identity : link.GetTotalTransform();
            foreach (var element in elements)
                foreach (var hit in FacesAt(element, xy, toHost))
                    yield return new Surface {
                        element_id = ModelCommands.Id(element), element_name = element.Name,
                        category = element.Category.Name,
                        link_instance_id = link == null ? null : ModelCommands.Id(link),
                        linked_document = link == null ? null : element.Document.Title,
                        surface_reference = hit.StableReference, host_point_m = LinkedRoomCommands.Coordinates(hit.HostPoint),
                        in_view_candidates = inViewCandidates
                    };
        }

        static IEnumerable<Surface> SearchLink(Document host, ViewPlan view, RevitLinkInstance link,
            Document source, XYZ xy, bool searchLoadedLinks)
        {
            var viewElements = ViewElements(host, view, link).ToElements();
            foreach (var surface in Search(viewElements, link, xy, true)) yield return surface;
            if (!searchLoadedLinks) yield break;
            var checkedIds = new HashSet<ElementId>(viewElements.Select(element => element.Id));
            var moreElements = SurfaceElements(new FilteredElementCollector(source))
                .Where(element => !checkedIds.Contains(element.Id));
            foreach (var surface in Search(moreElements, link, xy, false)) yield return surface;
        }

        static IEnumerable<SpotDimensionType> SpotTypes(Document host)
        {
            return new FilteredElementCollector(host).OfClass(typeof(SpotDimensionType)).Cast<SpotDimensionType>()
                .Where(type => type.StyleType == DimensionStyleType.SpotElevation);
        }

        internal static object Find(Document host, ViewPlan view, Dictionary<string, object> args)
        {
            const int limit = 50;
            var xy = ModelCommands.Point(args["point_xy_m"], 0);
            bool includeLinks = !args.ContainsKey("include_linked_floors") || (bool)args["include_linked_floors"];
            bool searchLoadedLinks = args.ContainsKey("search_loaded_links") && (bool)args["search_loaded_links"];
            var links = includeLinks
                ? new FilteredElementCollector(host).OfClass(typeof(RevitLinkInstance)).Cast<RevitLinkInstance>().ToArray()
                : new RevitLinkInstance[0];
            var loaded = links.Select(link => new { Link = link, Document = link.GetLinkDocument() }).ToArray();
            var surfaces = Search(ViewElements(host, view, null), null, xy, true)
                .Concat(loaded.Where(item => item.Document != null)
                    .SelectMany(item => SearchLink(host, view, item.Link, item.Document, xy, searchLoadedLinks)))
                .Take(limit + 1).ToArray();
            return new {
                view_id = ModelCommands.Id(view),
                surfaces = surfaces.Take(limit).OrderByDescending(s => s.in_view_candidates)
                    .ThenByDescending(s => s.host_point_m[2]).ToArray(),
                truncated = surfaces.Length > limit,
                unloaded_links = loaded.Where(item => item.Document == null).Select(item =>
                    new { link_instance_id = ModelCommands.Id(item.Link), name = item.Link.Name }).ToArray(),
                spot_elevation_types = SpotTypes(host).OrderBy(type => type.Name)
                    .Select(type => new { type_id = ModelCommands.Id(type), name = type.Name }).ToArray()
            };
        }

        internal static object Create(Document host, ViewPlan view, Dictionary<string, object> args)
        {
            var link = args.ContainsKey("link_instance_id")
                ? LinkedRoomCommands.LinkFromId(host, ModelCommands.Str(args, "link_instance_id")) : null;
            var source = link == null ? host : link.GetLinkDocument();
            var element = ModelCommands.GetById(source, ModelCommands.Str(args, "element_id"));
            if (element.Category == null ||
                !SurfaceCategories.Any(category => element.Category.Id.Value == (long)category))
                throw new ArgumentException("Choose an element from find_spot_elevation_surfaces.");
            if (link == null && !ViewElements(host, view, null).Any(candidate => candidate.Id == element.Id))
                throw new ArgumentException("The host element is no longer a candidate in this view.");
            if (link != null && link.IsHidden(view))
                throw new InvalidOperationException("The selected Revit link is hidden in this view.");

            var xy = ModelCommands.Point(args["point_xy_m"], 0);
            var stable = args["surface_reference"] as string;
            if (string.IsNullOrWhiteSpace(stable) || stable.Length > 1024)
                throw new ArgumentException("Supply the exact surface_reference returned by find_spot_elevation_surfaces.");
            SpotDimensionType type = null;
            if (args.ContainsKey("spot_elevation_type_id"))
            {
                type = ModelCommands.GetById(host, ModelCommands.Str(args, "spot_elevation_type_id")) as SpotDimensionType;
                if (type == null || type.StyleType != DimensionStyleType.SpotElevation)
                    throw new ArgumentException("Choose a Spot Elevation type ID returned by find_spot_elevation_surfaces.");
            }

            var toHost = link == null ? Transform.Identity : link.GetTotalTransform();
            var hits = FacesAt(element, xy, toHost).Where(hit => hit.StableReference == stable).ToArray();
            if (hits.Length != 1)
                throw new ArgumentException("The point no longer resolves to one hit on the selected surface. Run find_spot_elevation_surfaces again.");
            var hitPoint = hits[0].HostPoint;
            var reference = link == null ? hits[0].Reference : hits[0].Reference.CreateLinkReference(link);
            bool hasLeader = args.ContainsKey("leader_end_xy_m");
            var end = hasLeader ? ModelCommands.Point(args["leader_end_xy_m"], hitPoint.Z) : hitPoint;
            var bend = hitPoint;
            if (hasLeader)
            {
                double distance = end.DistanceTo(hitPoint);
                double minimum = UnitUtils.ConvertToInternalUnits(0.01, UnitTypeId.Meters);
                if (distance < minimum) throw new ArgumentException("The leader end must be at least 10 mm from the measured point.");
                var right = view.RightDirection.Normalize();
                double sign = (end - hitPoint).DotProduct(right) < 0 ? -1 : 1;
                double horizontal = Math.Min(UnitUtils.ConvertToInternalUnits(0.15, UnitTypeId.Meters), distance / 3);
                bend = end - right * (sign * horizontal);
            }
            var spot = host.Create.NewSpotElevation(view, reference, hitPoint, bend, end, hitPoint, hasLeader);
            if (spot == null) throw new InvalidOperationException("Revit could not place a Spot Elevation on the selected face in this view.");
            if (type != null && spot.GetTypeId() != type.Id)
            {
                var replacementId = spot.ChangeTypeId(type.Id);
                if (replacementId != ElementId.InvalidElementId) spot = host.GetElement(replacementId) as SpotDimension;
                if (spot == null || spot.GetTypeId() != type.Id)
                    throw new InvalidOperationException("Revit did not apply the requested Spot Elevation type.");
            }
            return new {
                spot_elevation_id = ModelCommands.Id(spot), view_id = ModelCommands.Id(view),
                spot_elevation_type_id = spot.GetTypeId().Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                element_id = ModelCommands.Id(element), link_instance_id = link == null ? null : ModelCommands.Id(link),
                host_point_m = LinkedRoomCommands.Coordinates(hitPoint)
            };
        }
    }
}
