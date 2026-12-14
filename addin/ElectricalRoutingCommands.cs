using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;

namespace RevitModeler
{
    internal sealed partial class ModelCommands
    {
        static double RoutingMillimetres(double feet)
        {
            return UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);
        }

        static string ConduitStandard(ConduitType type)
        {
            var standard = type.get_Parameter(BuiltInParameter.CONDUIT_STANDARD_TYPE_PARAM);
            if (standard == null) return null;
            if (standard.StorageType == StorageType.String) return standard.AsString();
            if (standard.StorageType == StorageType.ElementId)
            {
                var element = type.Document.GetElement(standard.AsElementId());
                if (element != null) return element.Name;
            }
            return standard.AsValueString();
        }

        static object ElectricalRoutingCatalog(Document doc)
        {
            var trays = Elements<CableTrayType>(doc).OrderBy(t => t.Name).Select(t => new {
                id = Id(t), name = t.Name, family = t.FamilyName, with_fittings = t.IsWithFitting
            }).ToArray();
            var conduits = Elements<ConduitType>(doc).OrderBy(t => t.Name).Select(t => new {
                id = Id(t), name = t.Name, family = t.FamilyName, with_fittings = t.IsWithFitting, standard = ConduitStandard(t)
            }).ToArray();
            var sizes = CableTraySizes.GetCableTraySizes(doc).Where(s => s.UsedInSizeLists)
                .Select(s => RoutingMillimetres(s.NominalDiameter)).OrderBy(n => n).ToArray();
            var standards = ConduitSizeSettings.GetConduitSizeSettings(doc).OrderBy(pair => pair.Key).Select(pair => new {
                standard = pair.Key, trade_diameters_mm = pair.Value.Where(s => s.UsedInSizeLists)
                    .Select(s => RoutingMillimetres(s.NominalDiameter)).OrderBy(n => n).ToArray()
            }).ToArray();
            return new { cable_tray_types = trays, tray_sizes_mm = sizes, conduit_types = conduits, conduit_standards = standards };
        }

        static Parameter RoutingSize(MEPCurve segment, BuiltInParameter key)
        {
            var parameter = segment.get_Parameter(key);
            if (parameter == null || parameter.StorageType != StorageType.Double)
                throw new InvalidOperationException("The selected type does not expose the required segment size.");
            return parameter;
        }

        static void SetRoutingSize(MEPCurve segment, BuiltInParameter key, double mm)
        {
            var parameter = RoutingSize(segment, key);
            if (Math.Abs(RoutingMillimetres(parameter.AsDouble()) - mm) <= 0.001) return;
            if (parameter.IsReadOnly || !parameter.Set(UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters)))
                throw new InvalidOperationException("Revit could not set " + parameter.Definition.Name + " on the segment.");
        }

        static Connector OpenRoutingEnd(MEPCurve segment, XYZ point)
        {
            var end = segment.ConnectorManager.Connectors.Cast<Connector>().FirstOrDefault(c =>
                c.ConnectorType == ConnectorType.End && !c.IsConnected && c.Origin.DistanceTo(point) < 1e-5);
            if (end == null) throw new InvalidOperationException("No open end connector at the requested route point.");
            return end;
        }

        static object CreateElectricalRun(Document doc, Level level, string tool, Dictionary<string, object> args)
        {
            bool tray = tool == "create_cable_tray_run";
            var type = GetById(doc, Str(args, "type_id"));
            if (tray ? !(type is CableTrayType) : !(type is ConduitType))
                throw new ArgumentException("Choose a type_id of the requested kind from get_electrical_routing_catalog.");
            var path = ((IList)args["path_m"]).Cast<object>().Select(ModelPoint).ToArray();
            if (path.Length < 2 || path.Length > 32) throw new ArgumentException("Supply 2 to 32 route points.");
            if (path.Length > 2 && !(tray ? ((CableTrayType)type).IsWithFitting : ((ConduitType)type).IsWithFitting))
                throw new ArgumentException("Choose a type with fittings for a route with bends.");
            var sizes = new Dictionary<BuiltInParameter, double>();
            if (tray)
            {
                sizes.Add(BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, Number(args["width_mm"], 0, 10000));
                sizes.Add(BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, Number(args["height_mm"], 0, 10000));
            }
            else sizes.Add(BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM, Number(args["diameter_mm"], 0, 10000));
            var segments = new List<MEPCurve>();
            var elbows = new List<FamilyInstance>();
            for (int i = 1; i < path.Length; i++)
            {
                MEPCurve segment = tray ? (MEPCurve)CableTray.Create(doc, type.Id, path[i-1], path[i], level.Id)
                    : Conduit.Create(doc, type.Id, path[i-1], path[i], level.Id);
                foreach (var size in sizes) SetRoutingSize(segment, size.Key, size.Value);
                segments.Add(segment);
            }
            doc.Regenerate();
            for (int i = 1; i < segments.Count; i++)
            {
                var first = OpenRoutingEnd(segments[i-1], path[i]);
                var second = OpenRoutingEnd(segments[i], path[i]);
                var elbow = doc.Create.NewElbowFitting(first, second);
                if (elbow == null) throw new InvalidOperationException("Revit could not create the elbow at route point " + (i + 1));
                elbows.Add(elbow);
                doc.Regenerate();
            }
            foreach (var segment in segments)
                foreach (var size in sizes)
                    if (Math.Abs(RoutingMillimetres(RoutingSize(segment, size.Key).AsDouble()) - size.Value) > 0.001)
                        throw new InvalidOperationException("The resulting size differs from the requested size. Check the project size catalog.");

            OpenRoutingEnd(segments.First(), path.First());
            OpenRoutingEnd(segments.Last(), path.Last());
            for (int i = 0; i < elbows.Count; i++)
            {
                var attached = elbows[i].MEPModel.ConnectorManager.Connectors.Cast<Connector>()
                    .Where(c => c.ConnectorType == ConnectorType.End && c.IsConnected)
                    .SelectMany(c => c.AllRefs.Cast<Connector>()).Where(c => c.ConnectorType == ConnectorType.End)
                    .Select(c => c.Owner.Id);
                if (!new HashSet<ElementId>(attached).SetEquals(new[] { segments[i].Id, segments[i+1].Id }))
                    throw new InvalidOperationException("The elbow at route point " + (i + 2) + " did not connect both adjacent segments.");
            }
            return new { type_id = Id(type), level_id = Id(level), segments = segments.Select(s => {
                var line = ((LocationCurve)s.Location).Curve;
                return new { element_id = Id(s), start_m = LinkedRoomCommands.Coordinates(line.GetEndPoint(0)),
                    end_m = LinkedRoomCommands.Coordinates(line.GetEndPoint(1)), length_m = LinkedRoomCommands.Metres(line.Length) };
            }).ToArray(), elbow_ids = elbows.Select(Id).ToArray() };
        }
    }
}
