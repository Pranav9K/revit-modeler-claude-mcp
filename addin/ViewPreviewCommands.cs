using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RevitModeler
{
    internal static class ViewPreviewCommands
    {
        internal static object GetCanvas()
        {
            return new { theme = UIThemeManager.CurrentCanvasTheme.ToString(), scope = "revit_session" };
        }

        internal static object SetCanvas(Dictionary<string, object> args)
        {
            var before = UIThemeManager.CurrentCanvasTheme;
            var theme = (UITheme)Enum.Parse(typeof(UITheme), ModelCommands.Str(args, "theme"));
            if (before != theme) UIThemeManager.CurrentCanvasTheme = theme;
            return new { before = before.ToString(), after = UIThemeManager.CurrentCanvasTheme.ToString(), scope = "revit_session" };
        }

        internal static object Export(Document doc, Dictionary<string, object> args)
        {
            var view = ModelCommands.GetById(doc, ModelCommands.Str(args, "view_id")) as View;
            if (view == null || view.IsTemplate || !view.CanBePrinted)
                throw new ArgumentException("Choose a printable, non-template Revit view or sheet.");
            object raw;
            int pixels = args.TryGetValue("pixel_size", out raw) ? Convert.ToInt32(raw, CultureInfo.InvariantCulture) : 1600;
            string directory = Path.Combine(Path.GetTempPath(), "RevitModelerPreviews", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            using (var options = new ImageExportOptions {
                ExportRange = ExportRange.SetOfViews, ZoomType = ZoomFitType.FitToPage,
                FitDirection = FitDirectionType.Horizontal, PixelSize = pixels,
                HLRandWFViewsFileType = ImageFileType.PNG, ShadowViewsFileType = ImageFileType.PNG,
                FilePath = Path.Combine(directory, "view")
            })
            {
                options.SetViewsAndSheets(new List<ElementId> { view.Id });
                doc.ExportImage(options);
            }
            var paths = Directory.GetFiles(directory, "*.png").OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
            if (paths.Length == 0) throw new InvalidOperationException("Revit did not produce a PNG for this view.");
            return new { view_id = ModelCommands.Id(view), view_name = view.Name, image_paths = paths };
        }
    }
}
