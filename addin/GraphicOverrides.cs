using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;

namespace RevitModeler
{
    internal static class GraphicOverrides
    {
        internal static string Id(ElementId id)
        {
            return id == ElementId.InvalidElementId ? null : id.Value.ToString(CultureInfo.InvariantCulture);
        }

        internal static int[] Rgb(Color color)
        {
            return color.IsValid ? new[] { (int)color.Red, color.Green, color.Blue } : null;
        }

        static object Line(Color color, ElementId pattern, int weight)
        {
            return new { color_rgb = Rgb(color), pattern_id = pattern == LinePatternElement.GetSolidPatternId() ? "solid" : Id(pattern),
                weight = weight == OverrideGraphicSettings.InvalidPenNumber ? (int?)null : weight };
        }

        static object Fill(Color color, ElementId pattern, bool visible)
        {
            return new { color_rgb = Rgb(color), pattern_id = Id(pattern), visible };
        }

        internal static object Describe(OverrideGraphicSettings g)
        {
            return new {
                halftone = g.Halftone, transparency = g.Transparency, detail_level = g.DetailLevel.ToString(),
                projection_line = Line(g.ProjectionLineColor, g.ProjectionLinePatternId, g.ProjectionLineWeight),
                cut_line = Line(g.CutLineColor, g.CutLinePatternId, g.CutLineWeight),
                surface_foreground = Fill(g.SurfaceForegroundPatternColor, g.SurfaceForegroundPatternId, g.IsSurfaceForegroundPatternVisible),
                surface_background = Fill(g.SurfaceBackgroundPatternColor, g.SurfaceBackgroundPatternId, g.IsSurfaceBackgroundPatternVisible),
                cut_foreground = Fill(g.CutForegroundPatternColor, g.CutForegroundPatternId, g.IsCutForegroundPatternVisible),
                cut_background = Fill(g.CutBackgroundPatternColor, g.CutBackgroundPatternId, g.IsCutBackgroundPatternVisible)
            };
        }

        static Color ReadColor(object value)
        {
            if (value is string && (string)value == "default") return Color.InvalidColorValue;
            var rgb = ((IList)value).Cast<object>().Select(c => Convert.ToByte(c, CultureInfo.InvariantCulture)).ToArray();
            return new Color(rgb[0], rgb[1], rgb[2]);
        }

        static ElementId PatternId(Document doc, string value, bool fill)
        {
            if (value == "default") return ElementId.InvalidElementId;
            if (!fill && value == "solid") return LinePatternElement.GetSolidPatternId();
            if (fill && value == "solid")
            {
                using (var collector = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)))
                {
                    var solid = collector.Cast<FillPatternElement>().FirstOrDefault(element => {
                        var pattern = element.GetFillPattern();
                        return pattern.Target == FillPatternTarget.Drafting && pattern.IsSolidFill;
                    });
                    if (solid != null) return solid.Id;
                }
                throw new InvalidOperationException("The project has no drafting solid fill pattern.");
            }

            var elementPattern = ModelCommands.GetById(doc, value);
            var fillPattern = elementPattern as FillPatternElement;
            if (fill && fillPattern != null && fillPattern.GetFillPattern().Target == FillPatternTarget.Drafting)
                return elementPattern.Id;
            if (!fill && elementPattern is LinePatternElement) return elementPattern.Id;
            throw new ArgumentException(fill ? "Choose a drafting fill pattern ID." : "Choose a line pattern ID.");
        }

        static void EditLayer(Document doc, Dictionary<string, object> settings, string name,
            Func<Color, OverrideGraphicSettings> color, Func<ElementId, OverrideGraphicSettings> pattern,
            Func<int, OverrideGraphicSettings> weight, Func<bool, OverrideGraphicSettings> visible)
        {
            object value;
            if (!settings.TryGetValue(name, out value)) return;
            var layer = (Dictionary<string, object>)value;
            if (layer.TryGetValue("pattern_id", out value)) pattern(PatternId(doc, (string)value, visible != null));
            if (layer.TryGetValue("color_rgb", out value)) color(ReadColor(value));
            if (layer.TryGetValue("weight", out value))
            {
                var number = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                weight(number == 0 ? OverrideGraphicSettings.InvalidPenNumber : number);
            }
            if (layer.TryGetValue("visible", out value)) visible((bool)value);
        }

        static void CopyWithoutTransparency(OverrideGraphicSettings source, OverrideGraphicSettings target)
        {
            target.SetHalftone(source.Halftone).SetDetailLevel(source.DetailLevel)
                .SetProjectionLineColor(source.ProjectionLineColor).SetProjectionLinePatternId(source.ProjectionLinePatternId)
                .SetProjectionLineWeight(source.ProjectionLineWeight)
                .SetCutLineColor(source.CutLineColor).SetCutLinePatternId(source.CutLinePatternId)
                .SetCutLineWeight(source.CutLineWeight)
                .SetSurfaceForegroundPatternId(source.SurfaceForegroundPatternId)
                .SetSurfaceForegroundPatternColor(source.SurfaceForegroundPatternColor)
                .SetSurfaceForegroundPatternVisible(source.IsSurfaceForegroundPatternVisible)
                .SetSurfaceBackgroundPatternId(source.SurfaceBackgroundPatternId)
                .SetSurfaceBackgroundPatternColor(source.SurfaceBackgroundPatternColor)
                .SetSurfaceBackgroundPatternVisible(source.IsSurfaceBackgroundPatternVisible)
                .SetCutForegroundPatternId(source.CutForegroundPatternId)
                .SetCutForegroundPatternColor(source.CutForegroundPatternColor)
                .SetCutForegroundPatternVisible(source.IsCutForegroundPatternVisible)
                .SetCutBackgroundPatternId(source.CutBackgroundPatternId)
                .SetCutBackgroundPatternColor(source.CutBackgroundPatternColor)
                .SetCutBackgroundPatternVisible(source.IsCutBackgroundPatternVisible);
        }

        internal static bool HasChanges(Dictionary<string, object> settings)
        {
            return settings.Keys.Any(key => key != "visible" && key != "enabled");
        }

        internal static void Apply(Document doc, OverrideGraphicSettings current, Dictionary<string, object> settings,
            Action<OverrideGraphicSettings> save)
        {
            object value;
            bool changeTransparency = settings.TryGetValue("transparency", out value);
            int transparency = changeTransparency ? Convert.ToInt32(value, CultureInfo.InvariantCulture) : 0;
            bool resetTransparency = changeTransparency && transparency == 0;
            bool reset = settings.TryGetValue("reset_graphics", out value) && (bool)value;
            using (var g = reset || resetTransparency ? new OverrideGraphicSettings() : new OverrideGraphicSettings(current))
            {
                if (resetTransparency && !reset) CopyWithoutTransparency(current, g);
                if (changeTransparency && transparency != 0) g.SetSurfaceTransparency(transparency);
                if (settings.TryGetValue("halftone", out value)) g.SetHalftone((bool)value);
                if (settings.TryGetValue("detail_level", out value))
                    g.SetDetailLevel((string)value == "by_view" ? ViewDetailLevel.Undefined :
                        (ViewDetailLevel)Enum.Parse(typeof(ViewDetailLevel), (string)value, true));
                if (settings.TryGetValue("line_color_rgb", out value))
                {
                    var color = ReadColor(value);
                    g.SetProjectionLineColor(color).SetCutLineColor(color);
                }
                EditLayer(doc, settings, "projection_line", g.SetProjectionLineColor, g.SetProjectionLinePatternId, g.SetProjectionLineWeight, null);
                EditLayer(doc, settings, "cut_line", g.SetCutLineColor, g.SetCutLinePatternId, g.SetCutLineWeight, null);
                EditLayer(doc, settings, "surface_foreground", g.SetSurfaceForegroundPatternColor, g.SetSurfaceForegroundPatternId, null, g.SetSurfaceForegroundPatternVisible);
                EditLayer(doc, settings, "surface_background", g.SetSurfaceBackgroundPatternColor, g.SetSurfaceBackgroundPatternId, null, g.SetSurfaceBackgroundPatternVisible);
                EditLayer(doc, settings, "cut_foreground", g.SetCutForegroundPatternColor, g.SetCutForegroundPatternId, null, g.SetCutForegroundPatternVisible);
                EditLayer(doc, settings, "cut_background", g.SetCutBackgroundPatternColor, g.SetCutBackgroundPatternId, null, g.SetCutBackgroundPatternVisible);
                save(g);
            }
        }

        internal static object Catalogue(Document doc)
        {
            using (var lines = new FilteredElementCollector(doc).OfClass(typeof(LinePatternElement)))
            using (var fills = new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)))
                return new {
                    solid_line_id = "solid",
                    line_patterns = lines.Cast<LinePatternElement>().OrderBy(p => p.Name)
                        .Select(p => new { id = ModelCommands.Id(p), name = p.Name }).ToArray(),
                    fill_patterns = fills.Cast<FillPatternElement>().OrderBy(p => p.Name).Select(element => {
                        var pattern = element.GetFillPattern();
                        return new { id = ModelCommands.Id(element), name = element.Name,
                            target = pattern.Target.ToString(), solid = pattern.IsSolidFill };
                    }).ToArray()
                };
        }
    }
}
