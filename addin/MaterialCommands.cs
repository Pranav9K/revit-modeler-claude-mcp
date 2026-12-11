using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static class MaterialCommands
    {
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        static string Id(Element element) { return element.Id.Value.ToString(Invariant); }
        static T Get<T>(Document doc, Dictionary<string, object> args, string key) where T : Element
        {
            long number;
            if (!long.TryParse(args[key] as string, NumberStyles.None, Invariant, out number) || number <= 0)
                throw new ArgumentException("Invalid " + key + ".");
            var element = doc.GetElement(new ElementId(number)) as T;
            if (element == null) throw new ArgumentException(key + " does not exist in the active project.");
            return element;
        }
        static int Integer(object raw, int min, int max, string name)
        {
            if (!(raw is int || raw is long)) throw new ArgumentException(name + " must be an integer.");
            long value = Convert.ToInt64(raw, Invariant);
            if (value < min || value > max) throw new ArgumentException(name + " is outside its supported range.");
            return (int)value;
        }
        internal static object Create(Document doc, Dictionary<string, object> args)
        {
            string name = args["name"] as string;
            if (string.IsNullOrWhiteSpace(name) || name.Length > 120 ||
                name.IndexOfAny(new[] { '{', '}', '[', ']', '|', ';', '<', '>', '?', '`', '~' }) >= 0)
                throw new ArgumentException("Supply a unique material name without Revit-prohibited characters.");
            if (new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>()
                .Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("A material with that name already exists. Use its ID instead.");
            var raw = args["color_rgb"] as System.Collections.IList;
            if (raw == null || raw.Count != 3) throw new ArgumentException("Supply three RGB color channels.");
            var color = new Color((byte)Integer(raw[0], 0, 255, "red"),
                (byte)Integer(raw[1], 0, 255, "green"),
                (byte)Integer(raw[2], 0, 255, "blue"));
            int transparency = Integer(args["transparency"], 0, 100, "transparency");
            var material = doc.GetElement(Material.Create(doc, name)) as Material;
            if (material == null) throw new InvalidOperationException("Revit did not create the material.");
            material.Color = color;
            material.UseRenderAppearanceForShading = false;
            material.Transparency = transparency;
            var solid = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement))
                .Cast<FillPatternElement>().FirstOrDefault(p => p.GetFillPattern().IsSolidFill &&
                    p.GetFillPattern().Target == FillPatternTarget.Drafting);
            if (solid != null)
            {
                material.SurfaceForegroundPatternId = solid.Id;
                material.SurfaceForegroundPatternColor = color;
                material.CutForegroundPatternId = solid.Id;
                material.CutForegroundPatternColor = color;
            }
            return new { material_id = Id(material), name = material.Name,
                color_rgb = new[] { (int)color.Red, (int)color.Green, (int)color.Blue }, transparency };
        }
        internal static object Assign(Document doc, Dictionary<string, object> args)
        {
            var element = Get<Element>(doc, args, "element_id");
            var material = Get<Material>(doc, args, "material_id");
            if (element is ElementType)
                throw new ArgumentException("Supply an element instance ID, not a shared type ID.");
            var host = element as HostObject;
            if (host != null)
            {
                if (args.ContainsKey("parameter_name"))
                    throw new ArgumentException("Use layer_index for a layered host, not parameter_name.");
                var originalType = doc.GetElement(host.GetTypeId()) as HostObjAttributes;
                var structure = originalType == null ? null : originalType.GetCompoundStructure();
                if (structure == null || structure.LayerCount == 0)
                    throw new ArgumentException("This host element has no editable compound layers.");
                object indexValue;
                bool hasIndex = args.TryGetValue("layer_index", out indexValue);
                if (!hasIndex && structure.LayerCount > 1)
                    throw new ArgumentException("This type has " + structure.LayerCount + " layers. Supply layer_index (starting at zero).");
                int index = hasIndex ? Integer(indexValue, 0, structure.LayerCount - 1, "layer_index") : 0;
                string typeName = "MCP Material Type " + Id(element) + " " + Guid.NewGuid().ToString("N").Substring(0, 8);
                var changedType = originalType.Duplicate(typeName) as HostObjAttributes;
                if (changedType == null) throw new InvalidOperationException("Revit could not duplicate the host type.");
                var copy = changedType.GetCompoundStructure();
                copy.SetMaterialId(index, material.Id);
                changedType.SetCompoundStructure(copy);
                host.ChangeTypeId(changedType.Id);
                return new { element_id = Id(element), material_id = Id(material),
                    original_type_id = Id(originalType), new_type_id = Id(changedType), layer_index = index };
            }
            if (args.ContainsKey("layer_index"))
                throw new ArgumentException("layer_index is only supported for compound walls, floors, ceilings and roofs.");
            object parameterNameRaw;
            string parameterName = args.TryGetValue("parameter_name", out parameterNameRaw) ? parameterNameRaw as string : null;
            var matches = element.Parameters.Cast<Parameter>()
                .Where(p => !p.IsReadOnly && p.StorageType == StorageType.ElementId &&
                    p.Definition.GetDataType() == SpecTypeId.Reference.Material &&
                    (parameterName == null || p.Definition.Name == parameterName)).ToList();
            if (matches.Count != 1)
                throw new ArgumentException(matches.Count == 0
                    ? "This element has no writable instance material parameter matching the request. Family/type geometry may require editing its family."
                    : "Several writable material parameters exist: " + string.Join(", ", matches.Select(p => p.Definition.Name)) + ". Supply parameter_name.");
            if (!matches[0].Set(material.Id) || matches[0].AsElementId() != material.Id)
                throw new InvalidOperationException("Revit did not apply the material parameter.");
            return new { element_id = Id(element), material_id = Id(material), parameter_name = matches[0].Definition.Name };
        }
    }
}
